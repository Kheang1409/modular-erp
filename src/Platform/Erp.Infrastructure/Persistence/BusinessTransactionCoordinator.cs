using System.Data;
using System.Data.Common;
using Erp.Abstractions.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Erp.Infrastructure.Persistence;

/// <summary>
/// Coordinates one local PostgreSQL transaction across explicitly enlisted participant contexts.
/// The root participant's connection is used for the transaction; nested participants are enlisted in the same transaction.
/// </summary>
public sealed class BusinessTransactionCoordinator : IBusinessTransactionCoordinator
{
    private readonly HashSet<ITransactionParticipant> _participants = new(ReferenceEqualityComparer.Instance);
    private readonly List<BusinessTransactionScope> _scopes = [];
    private DbConnection? _transactionConnection;
    private IDbContextTransaction? _transaction;
    private bool _rollbackOnly;
    private bool _faulted;

    public BusinessTransactionCoordinator() { }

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
            // Use the passed participant as the root context
            if (participant is not DbContext rootDbContext)
                throw new InvalidOperationException("Root participant must be a DbContext.");

            _transactionConnection = rootDbContext.Database.GetDbConnection();
            if (_transactionConnection.State != System.Data.ConnectionState.Open)
                await _transactionConnection.OpenAsync(cancellationToken);

            // Begin transaction on the participant's connection
            _transaction = await rootDbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);

            // Verify no pending changes
            if (rootDbContext.ChangeTracker.HasChanges() || participant.HasPendingChanges)
                throw new InvalidOperationException("Begin the business transaction before staging persistence changes.");

            _participants.Add(participant);

            var scope = new BusinessTransactionScope(this, isRoot, participant);
            _scopes.Add(scope);
            return scope;
        }

        try
        {
            // Enlist the passed participant directly in the shared transaction
            await participant.EnlistAsync(_transaction!.GetDbTransaction(), cancellationToken);

            if (_participants.Add(participant))
            {
                // The participant is now enlisted
            }

            var scope = new BusinessTransactionScope(this, isRoot, participant);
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

        // Coordinator does not own participant contexts or their connection - they belong to the caller
        _participants.Clear();
        _transactionConnection = null;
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