using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Erp.Abstractions.Auditing;
using Erp.Abstractions.Context;
using Erp.Abstractions.Persistence;
using Erp.Abstractions.Observability;
using Erp.Modules.Contacts.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Erp.Modules.Purchasing;

public interface ISupplierSourcingService
{
    Task<IReadOnlyList<SupplierContractDto>> ContractsAsync(CancellationToken cancellationToken);
    Task<SupplierContractDto?> ContractAsync(Guid id, CancellationToken cancellationToken);
    Task<SupplierContractDto> CreateContractAsync(SupplierContractRequest request, CancellationToken cancellationToken);
    Task<SupplierContractDto> TransitionContractAsync(Guid id, SupplierContractState target, SupplierContractActionRequest request, CancellationToken cancellationToken);
    Task<IReadOnlyList<SupplierEvaluationDto>> EvaluationsAsync(Guid? supplierId, CancellationToken cancellationToken);
    Task<SupplierEvaluationDto?> EvaluationAsync(Guid id, CancellationToken cancellationToken);
    Task<SupplierEvaluationDto> EvaluateSupplierAsync(SupplierEvaluationRequest request, CancellationToken cancellationToken);
}

public sealed class SupplierSourcingService(
    PurchasingDbContext database,
    ISupplierDocumentDirectory suppliers,
    ITenantContext tenant,
    ICompanyContext company,
    IClock clock,
    IAuditLogWriter audit,
    IBusinessTransactionCoordinator transactions,
    ILogger<SupplierSourcingService> logger) : ISupplierSourcingService
{
    public async Task<IReadOnlyList<SupplierContractDto>> ContractsAsync(CancellationToken cancellationToken)
    {
        using var activity = ActivitySources.Purchasing.StartActivity("Purchasing.Contracts.List", ActivityKind.Internal);
        activity?.SetTag("erp.module", "purchasing");
        activity?.SetTag("erp.operation", "contracts_list");

        return (await database.SupplierContracts.AsNoTracking().OrderBy(x => x.SupplierName).ThenBy(x => x.EndsOn)
            .ToListAsync(cancellationToken)).Select(ContractDto).ToArray();
    }

    public async Task<SupplierContractDto?> ContractAsync(Guid id, CancellationToken cancellationToken)
    {
        using var activity = ActivitySources.Purchasing.StartActivity("Purchasing.Contracts.Get", ActivityKind.Internal);
        activity?.SetTag("erp.module", "purchasing");
        activity?.SetTag("erp.operation", "contracts_get");
        activity?.SetTag("erp.contract_id", id.ToString());

        return await database.SupplierContracts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, cancellationToken) is { } contract
            ? ContractDto(contract)
            : null;
    }

    public async Task<SupplierContractDto> CreateContractAsync(SupplierContractRequest request, CancellationToken cancellationToken)
    {
        using var activity = ActivitySources.Purchasing.StartActivity("Purchasing.Contracts.Create", ActivityKind.Internal);
        activity?.SetTag("erp.module", "purchasing");
        activity?.SetTag("erp.operation", "contracts_create");
        activity?.SetTag("erp.supplier_id", request.SupplierId.ToString());

        ValidateContract(request);
        await using var transaction = await transactions.BeginAsync(database, cancellationToken);
        var txDb = transaction.GetEnlistedContext<PurchasingDbContext>();
        var supplier = await SupplierAsync(request.SupplierId, cancellationToken);
        var currency = NormalizeCurrency(request.CurrencyCode);
        var now = clock.UtcNow;
        var contract = new SupplierContract
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId(),
            CompanyId = CompanyId(),
            SupplierId = supplier.Id,
            SupplierName = supplier.DisplayName,
            ContractNumber = request.ContractNumber.Trim(),
            Title = request.Title.Trim(),
            StartsOn = request.StartsOn,
            EndsOn = request.EndsOn,
            ContractValue = request.ContractValue is null ? null : decimal.Round(request.ContractValue.Value, 4, MidpointRounding.ToEven),
            CurrencyCode = currency,
            State = SupplierContractState.Draft,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
            ConcurrencyStamp = Stamp()
        };
        txDb.SupplierContracts.Add(contract);
        await SaveAsync(txDb, cancellationToken);
        await AuditAsync("purchasing.supplier_contract.created", contract, cancellationToken);
        var result = ContractDto(contract);

        activity?.SetTag("erp.contract_id", contract.Id.ToString());
        activity?.SetTag("erp.contract_number", contract.ContractNumber);

        var userId = User();
        PurchasingLog.SupplierContractCreated(logger, contract.Id, supplier.Id, contract.ContractNumber);
        PurchasingMetrics.SupplierContractsCreated.Add(1);

        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    public async Task<SupplierContractDto> TransitionContractAsync(
        Guid id, SupplierContractState target, SupplierContractActionRequest request, CancellationToken cancellationToken)
    {
        using var activity = ActivitySources.Purchasing.StartActivity("Purchasing.Contracts.Transition", ActivityKind.Internal);
        activity?.SetTag("erp.module", "purchasing");
        activity?.SetTag("erp.operation", "contracts_transition");
        activity?.SetTag("erp.contract_id", id.ToString());
        activity?.SetTag("erp.target_state", target.ToString());

        await using var transaction = await transactions.BeginAsync(database, cancellationToken);
        var txDb = transaction.GetEnlistedContext<PurchasingDbContext>();
        var contract = await txDb.SupplierContracts.SingleOrDefaultAsync(x => x.Id == id, cancellationToken)
            ?? throw new KeyNotFoundException();
        if (!StringComparer.Ordinal.Equals(contract.ConcurrencyStamp, request.ConcurrencyStamp))
            throw new PurchasingConcurrencyException();
        var allowed = (contract.State, target) switch
        {
            (SupplierContractState.Draft, SupplierContractState.Active) => true,
            (SupplierContractState.Active, SupplierContractState.Terminated) => true,
            _ => false
        };
        if (!allowed) throw Error("state", $"Cannot move supplier contract from {contract.State} to {target}.");
        if (target == SupplierContractState.Active && contract.EndsOn < DateOnly.FromDateTime(clock.UtcNow.UtcDateTime))
            throw Error("endsOn", "An expired supplier contract cannot be activated.");
        var fromState = contract.State;
        contract.State = target;
        contract.UpdatedAtUtc = clock.UtcNow;
        contract.TerminatedAtUtc = target == SupplierContractState.Terminated ? clock.UtcNow : null;
        contract.ConcurrencyStamp = Stamp();
        await SaveAsync(txDb, cancellationToken);
        await AuditAsync($"purchasing.supplier_contract.{target.ToString().ToLowerInvariant()}", contract, cancellationToken);
        var result = ContractDto(contract);

        activity?.SetTag("erp.from_state", fromState.ToString());
        activity?.SetTag("erp.to_state", target.ToString());

        var userId = User();
        PurchasingLog.SupplierContractStateChanged(logger, id, fromState.ToString(), target.ToString(), userId);
        PurchasingMetrics.SupplierContractsStateChanged.Add(1);

        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    public async Task<IReadOnlyList<SupplierEvaluationDto>> EvaluationsAsync(Guid? supplierId, CancellationToken cancellationToken)
    {
        using var activity = ActivitySources.Purchasing.StartActivity("Purchasing.Evaluations.List", ActivityKind.Internal);
        activity?.SetTag("erp.module", "purchasing");
        activity?.SetTag("erp.operation", "evaluations_list");
        if (supplierId.HasValue) activity?.SetTag("erp.supplier_id", supplierId.Value.ToString());

        var query = database.SupplierEvaluations.AsNoTracking();
        if (supplierId.HasValue) query = query.Where(x => x.SupplierId == supplierId.Value);
        return (await query.OrderByDescending(x => x.AssessedOn).ThenByDescending(x => x.CreatedAtUtc)
            .Take(500).ToListAsync(cancellationToken)).Select(EvaluationDto).ToArray();
    }

    public async Task<SupplierEvaluationDto?> EvaluationAsync(Guid id, CancellationToken cancellationToken)
    {
        using var activity = ActivitySources.Purchasing.StartActivity("Purchasing.Evaluations.Get", ActivityKind.Internal);
        activity?.SetTag("erp.module", "purchasing");
        activity?.SetTag("erp.operation", "evaluations_get");
        activity?.SetTag("erp.evaluation_id", id.ToString());

        return await database.SupplierEvaluations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, cancellationToken) is { } evaluation
            ? EvaluationDto(evaluation)
            : null;
    }

    public async Task<SupplierEvaluationDto> EvaluateSupplierAsync(SupplierEvaluationRequest request, CancellationToken cancellationToken)
    {
        using var activity = ActivitySources.Purchasing.StartActivity("Purchasing.Evaluations.Create", ActivityKind.Internal);
        activity?.SetTag("erp.module", "purchasing");
        activity?.SetTag("erp.operation", "evaluations_create");
        activity?.SetTag("erp.supplier_id", request.SupplierId.ToString());

        ValidateEvaluation(request);
        await using var transaction = await transactions.BeginAsync(database, cancellationToken);
        var txDb = transaction.GetEnlistedContext<PurchasingDbContext>();
        var supplier = await SupplierAsync(request.SupplierId, cancellationToken);
        var evaluation = new SupplierEvaluation
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId(),
            CompanyId = CompanyId(),
            SupplierId = supplier.Id,
            SupplierName = supplier.DisplayName,
            AssessedOn = request.AssessedOn,
            QualityScore = request.QualityScore,
            DeliveryScore = request.DeliveryScore,
            ResponsivenessScore = request.ResponsivenessScore,
            Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim(),
            CreatedAtUtc = clock.UtcNow
        };
        txDb.SupplierEvaluations.Add(evaluation);
        await SaveAsync(txDb, cancellationToken);
        var result = EvaluationDto(evaluation);
        audit.Append(new("purchasing.supplier_evaluation.created", nameof(SupplierEvaluation), evaluation.Id.ToString(),
            null, null, JsonSerializer.Serialize(result)));
        await audit.FlushAsync(cancellationToken);

        activity?.SetTag("erp.evaluation_id", evaluation.Id.ToString());
        activity?.SetTag("erp.overall_score", result.OverallScore.ToString(CultureInfo.InvariantCulture));

        PurchasingLog.SupplierEvaluationCreated(logger, evaluation.Id, supplier.Id, request.QualityScore, request.DeliveryScore, request.ResponsivenessScore);
        PurchasingMetrics.SupplierEvaluationsCreated.Add(1);
        PurchasingMetrics.SupplierEvaluationOverallScore.Record((double)result.OverallScore);

        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    private async Task<CustomerDocumentReference> SupplierAsync(Guid id, CancellationToken cancellationToken) =>
        await suppliers.FindAsync(id, cancellationToken) is { IsArchived: false } supplier
            && supplier.Id != Guid.Empty
            ? EnsureSupplier(supplier)
            : throw Error("supplierId", "The supplier must be an active supplier in this company.");

    private static CustomerDocumentReference EnsureSupplier(CustomerDocumentReference supplier)
    {
        if (supplier.IsArchived) throw Error("supplierId", "The supplier must be active.");
        return supplier;
    }

    private static async Task SaveAsync(PurchasingDbContext txDb, CancellationToken cancellationToken)
    {
        try { await txDb.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateConcurrencyException) { throw new PurchasingConcurrencyException(); }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw Error("duplicate", "A contract number or supplier assessment already exists for this supplier and date.");
        }
    }

    private async Task AuditAsync(string action, SupplierContract contract, CancellationToken cancellationToken)
    {
        audit.Append(new(action, nameof(SupplierContract), contract.Id.ToString(), null, null, JsonSerializer.Serialize(ContractDto(contract))));
        await audit.FlushAsync(cancellationToken);
    }

    private Guid TenantId() => tenant.TenantId?.Value ?? throw new InvalidOperationException("An active tenant is required.");
    private Guid CompanyId() => company.CompanyId?.Value ?? throw new InvalidOperationException("An active company is required.");
    private static Guid? User() => null; // No HTTP context available in this service
    private static string Stamp() => Guid.NewGuid().ToString("N");
    private SupplierContractDto ContractDto(SupplierContract contract) => new(
        contract.Id, contract.SupplierId, contract.SupplierName, contract.ContractNumber, contract.Title, contract.StartsOn,
        contract.EndsOn, contract.ContractValue, contract.CurrencyCode, contract.State,
        contract.State == SupplierContractState.Active && contract.EndsOn < DateOnly.FromDateTime(clock.UtcNow.UtcDateTime),
        contract.CreatedAtUtc, contract.UpdatedAtUtc, contract.ConcurrencyStamp);
    private static SupplierEvaluationDto EvaluationDto(SupplierEvaluation evaluation) => new(
        evaluation.Id, evaluation.SupplierId, evaluation.SupplierName, evaluation.AssessedOn,
        evaluation.QualityScore, evaluation.DeliveryScore, evaluation.ResponsivenessScore,
        decimal.Round((evaluation.QualityScore + evaluation.DeliveryScore + evaluation.ResponsivenessScore) / 3m, 2),
        evaluation.Notes, evaluation.CreatedAtUtc);

    private static void ValidateContract(SupplierContractRequest request)
    {
        if (request.SupplierId == Guid.Empty) throw Error("supplierId", "A supplier is required.");
        if (string.IsNullOrWhiteSpace(request.ContractNumber) || request.ContractNumber.Trim().Length > 100)
            throw Error("contractNumber", "A contract number is required and must be 100 characters or fewer.");
        if (string.IsNullOrWhiteSpace(request.Title) || request.Title.Trim().Length > 200)
            throw Error("title", "A title is required and must be 200 characters or fewer.");
        if (request.StartsOn == default || request.EndsOn < request.StartsOn)
            throw Error("endsOn", "The end date must be on or after the start date.");
        if (request.ContractValue is < 0 or > 999999999999m) throw Error("contractValue", "Contract value must be non-negative.");
        var currency = NormalizeCurrency(request.CurrencyCode);
        if (request.ContractValue.HasValue != (currency is not null))
            throw Error("currencyCode", "A contract value and its currency must be provided together.");
    }

    private void ValidateEvaluation(SupplierEvaluationRequest request)
    {
        if (request.SupplierId == Guid.Empty) throw Error("supplierId", "A supplier is required.");
        if (request.AssessedOn == default || request.AssessedOn > DateOnly.FromDateTime(clock.UtcNow.UtcDateTime))
            throw Error("assessedOn", "Assessment date must be today or earlier.");
        if (request.QualityScore is < 1 or > 5 || request.DeliveryScore is < 1 or > 5 || request.ResponsivenessScore is < 1 or > 5)
            throw Error("scores", "Quality, delivery, and responsiveness scores must each be between 1 and 5.");
        if (request.Notes?.Length > 2000) throw Error("notes", "Evaluation notes must be 2,000 characters or fewer.");
    }

    private static string? NormalizeCurrency(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var code = value.Trim().ToUpperInvariant();
        if (code.Length != 3 || code.Any(character => character is < 'A' or > 'Z'))
            throw Error("currencyCode", "Currency must be a three-letter ISO code.");
        return code;
    }

    private static PurchasingValidationException Error(string key, string message) =>
        new(new Dictionary<string, string[]> { [key] = [message] });
}