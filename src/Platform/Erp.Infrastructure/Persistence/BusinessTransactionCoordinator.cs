using System.Data;
using System.Data.Common;
using Erp.Abstractions.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace Erp.Infrastructure.Persistence;

/// <summary>
/// Coordinates one local PostgreSQL transaction across explicitly enlisted contexts using DbContext factories.
/// Each transaction gets its own dedicated connection; participating contexts are created from factories
/// and enlisted in the shared transaction. Pooled contexts (AddDbContextPool) are used for read-only
/// operations outside of explicit transactions.
/// </summary>
public sealed class BusinessTransactionCoordinator(
    IDbContextFactory<PlatformDbContext> platformDbContextFactory,
    IServiceProvider serviceProvider) : IBusinessTransactionCoordinator
{
    private readonly HashSet<ITransactionParticipant> _participants = new(ReferenceEqualityComparer.Instance);
    private readonly List<BusinessTransactionScope> _scopes = [];
    private DbConnection? _transactionConnection;
    private PlatformDbContext? _platformContext;
    private IDbContextTransaction? _transaction;
    private bool _rollbackOnly;
    private bool _faulted;

    public async Task<IBusinessTransaction> BeginAsync(
        ITransactionParticipant participant,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(participant);
        cancellationToken.ThrowIfCancellationRequested();

        if (_faulted)
            throw new InvalidOperationException("Transaction cleanup failed. Start the next operation in a fresh service scope.");
        if (_rollbackOnly)
            throw new InvalidOperationException("The current operation must roll back before another transaction can begin.");
        if (_transaction is not null && _scopes.Count != 0)
            throw new InvalidOperationException("Dispose the completed transaction scope before starting another operation.");

        var isRoot = _scopes.Count == 0;

        if (isRoot)
        {
            // Create a new dedicated connection for this transaction
            _platformContext = await platformDbContextFactory.CreateDbContextAsync(cancellationToken);
            _transactionConnection = _platformContext.Database.GetDbConnection();
            await _transactionConnection.OpenAsync(cancellationToken);

            // Begin transaction on the platform context
            _transaction = await _platformContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);

            // Verify no pending changes in the new context
            if (_platformContext.ChangeTracker.HasChanges() || participant.HasPendingChanges)
                throw new InvalidOperationException("Begin the business transaction before staging persistence changes.");

            _participants.Add(_platformContext);
        }

        try
        {
            // Create a NEW instance of the participant's DbContext type using its factory,
            // enlisted in the shared transaction.
            var participantType = participant.GetType();
            var factoryType = typeof(IDbContextFactory<>).MakeGenericType(participantType);
            var factory = serviceProvider.GetRequiredService(factoryType);

            var createDbContextAsync = factoryType.GetMethod(nameof(IDbContextFactory<DbContext>.CreateDbContextAsync))!;
            var task = (Task)createDbContextAsync.Invoke(factory, [cancellationToken])!;
            await task.ConfigureAwait(false);
            var resultProperty = task.GetType().GetProperty("Result");
            var newParticipant = (ITransactionParticipant)resultProperty!.GetValue(task)!;

            // Enlist the new participant in the shared transaction
            await newParticipant.EnlistAsync(_transaction!.GetDbTransaction(), cancellationToken);

            if (_participants.Add(newParticipant))
            {
                // The participant is now enlisted
            }

            var scope = new BusinessTransactionScope(this, isRoot, newParticipant);
            _scopes.Add(scope);
            return scope;
        }
        catch (Exception exception)
        {
            _rollbackOnly = true;
            if (isRoot)
            {
                await RollbackAfterFailureAsync(exception);
                _rollbackOnly = false;
            }
            throw;
        }
    }

    private async Task CommitAsync(BusinessTransactionScope scope, CancellationToken cancellationToken)
    {
        EnsureActive(scope);
        if (scope.Completed)
            throw new InvalidOperationException("This transaction scope has already completed.");
        if (!ReferenceEquals(_scopes[^1], scope))
            throw new InvalidOperationException("Complete and dispose nested transaction scopes before committing their parent.");
        if (_rollbackOnly)
            throw new InvalidOperationException("An unfinished nested transaction requires the entire operation to roll back.");
        cancellationToken.ThrowIfCancellationRequested();

        if (!scope.IsRoot)
        {
            scope.Completed = true;
            return;
        }

        try
        {
            // Save changes for all participants
            foreach (var participant in _participants)
            {
                if (participant is DbContext ctx && ctx.ChangeTracker.HasChanges())
                {
                    await ctx.SaveChangesAsync(cancellationToken);
                }
            }

            await _transaction!.CommitAsync(cancellationToken);
            scope.Completed = true;
        }
        catch (Exception exception)
        {
            _rollbackOnly = true;
            await RollbackAfterFailureAsync(exception);
            throw;
        }

        await FinishAsync(rollback: false);
    }

    private async ValueTask DisposeAsync(BusinessTransactionScope scope)
    {
        if (!_scopes.Contains(scope)) return;

        if (scope.IsRoot || !ReferenceEquals(_scopes[^1], scope))
        {
            // Out-of-order disposal always rolls back and cannot leave a connection enlisted.
            try
            {
                if (_transaction is not null)
                    await FinishAsync(rollback: !scope.IsRoot || !scope.Completed || _rollbackOnly);
            }
            finally
            {
                _scopes.Clear();
                _rollbackOnly = false;
            }
            return;
        }

        if (!scope.Completed) _rollbackOnly = true;
        _scopes.RemoveAt(_scopes.Count - 1);
    }

    private void EnsureActive(BusinessTransactionScope scope)
    {
        ObjectDisposedException.ThrowIf(!_scopes.Contains(scope) || _transaction is null, scope);
    }

    private async Task RollbackAfterFailureAsync(Exception originalException)
    {
        try { await FinishAsync(rollback: true); }
        catch (Exception cleanupException)
        {
            // Preserve the business failure while retaining evidence of a failed cleanup.
            originalException.Data["TransactionCleanupException"] = cleanupException;
        }
    }

    private async Task FinishAsync(bool rollback)
    {
        var transaction = _transaction;
        var participants = _participants.ToArray();
        _participants.Clear();
        var errors = new List<Exception>();

        if (rollback)
        {
            try
            {
                if (transaction is not null)
                    await transaction.RollbackAsync(CancellationToken.None);
            }
            catch (Exception exception) { errors.Add(exception); }
        }

        foreach (var participant in participants)
        {
            try { await participant.EnlistAsync(null, CancellationToken.None); }
            catch (Exception exception) { errors.Add(exception); }
        }

        try
        {
            if (transaction is not null)
                await transaction.DisposeAsync();
        }
        catch (Exception exception) { errors.Add(exception); }

        if (rollback)
        {
            foreach (var participant in participants)
            {
                try { participant.DiscardChanges(); }
                catch (Exception exception) { errors.Add(exception); }
            }
        }

        // Dispose the platform context and connection
        if (_platformContext is not null)
        {
            try { await _platformContext.DisposeAsync(); }
            catch (Exception exception) { errors.Add(exception); }
            _platformContext = null;
        }

        if (_transactionConnection is not null)
        {
            try { await _transactionConnection.DisposeAsync(); }
            catch (Exception exception) { errors.Add(exception); }
            _transactionConnection = null;
        }

        _transaction = null;

        if (errors.Count != 0)
        {
            _faulted = true;
            throw new AggregateException("One or more database transaction cleanup operations failed.", errors);
        }
    }

    private sealed class BusinessTransactionScope(
        BusinessTransactionCoordinator coordinator,
        bool isRoot,
        ITransactionParticipant enlistedParticipant) : IBusinessTransaction
    {
        public bool IsRoot { get; } = isRoot;
        public bool Completed { get; set; }
        public ITransactionParticipant EnlistedParticipant { get; } = enlistedParticipant;

        public Task CommitAsync(CancellationToken cancellationToken) => coordinator.CommitAsync(this, cancellationToken);
        public ValueTask DisposeAsync() => coordinator.DisposeAsync(this);

        public TContext GetEnlistedContext<TContext>() where TContext : class, ITransactionParticipant
        {
            if (EnlistedParticipant is TContext context)
                return context;
            throw new InvalidOperationException($"The enlisted participant is not of type {typeof(TContext).Name}.");
        }
    }
}