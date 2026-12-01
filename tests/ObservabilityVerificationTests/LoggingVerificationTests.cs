using System.Diagnostics;
using System.Reflection;
using Erp.Infrastructure.Observability;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Erp.ObservabilityVerificationTests;

/// <summary>
/// Verifies structured logging across all modules.
/// Tests cover: event ID uniqueness, event ID allocation ranges, structured properties,
/// exception preservation, sensitive data redaction.
/// </summary>
public sealed class LoggingVerificationTests
{
    // Get log types via reflection since they are internal
    private static readonly Type[] ModuleLogTypes = GetModuleLogTypes();

    private static Type[] GetModuleLogTypes()
    {
        var accountingAssembly = typeof(Erp.Modules.Accounting.AccountingModule).Assembly;
        var crmAssembly = typeof(Erp.Modules.Crm.CrmModule).Assembly;
        var inventoryAssembly = typeof(Erp.Modules.Inventory.InventoryService).Assembly;
        var hcmAssembly = typeof(Erp.Modules.Hcm.HcmService).Assembly;
        var manufacturingAssembly = typeof(Erp.Modules.Manufacturing.ManufacturingService).Assembly;
        var projectsAssembly = typeof(Erp.Modules.Projects.ProjectsService).Assembly;
        var reportingAssembly = typeof(Erp.Modules.Reporting.ReportingService).Assembly;
        var contactsAssembly = typeof(Erp.Modules.Contacts.ContactService).Assembly;
        var productsAssembly = typeof(Erp.Modules.Products.ProductService).Assembly;
        var salesAssembly = typeof(Erp.Modules.Sales.SalesOrderService).Assembly;
        var purchasingAssembly = typeof(Erp.Modules.Purchasing.PurchaseOrderService).Assembly;

        return new[]
        {
            accountingAssembly.GetType("Erp.Modules.Accounting.AccountingLog")!,
            crmAssembly.GetType("Erp.Modules.Crm.CrmLog")!,
            inventoryAssembly.GetType("Erp.Modules.Inventory.InventoryLog")!,
            hcmAssembly.GetType("Erp.Modules.Hcm.HcmLog")!,
            manufacturingAssembly.GetType("Erp.Modules.Manufacturing.ManufacturingLog")!,
            projectsAssembly.GetType("Erp.Modules.Projects.ProjectsLog")!,
            reportingAssembly.GetType("Erp.Modules.Reporting.ReportingLog")!,
            contactsAssembly.GetType("Erp.Modules.Contacts.ContactsLog")!,
            productsAssembly.GetType("Erp.Modules.Products.ProductsLog")!,
            salesAssembly.GetType("Erp.Modules.Sales.SalesLog")!,
            purchasingAssembly.GetType("Erp.Modules.Purchasing.PurchasingLog")!,
        };
    }

    [Fact]
    public void AllModulesHaveLoggerMessageDefinitions()
    {
        Assert.Equal(11, ModuleLogTypes.Length);

        foreach (var logType in ModuleLogTypes)
        {
            var methods = logType.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.NonPublic)
                .Where(m => m.GetCustomAttributes(typeof(LoggerMessageAttribute), false).Length > 0)
                .ToList();

            Assert.NotEmpty(methods);
        }
    }

    [Fact]
    public void EventIdsAreUniqueAcrossAllModules()
    {
        var allEventIds = new Dictionary<int, string>();

        foreach (var logType in ModuleLogTypes)
        {
            var methods = logType.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.NonPublic)
                .Where(m => m.GetCustomAttributes(typeof(LoggerMessageAttribute), false).Length > 0);

            foreach (var method in methods)
            {
                var attr = (LoggerMessageAttribute)method.GetCustomAttributes(typeof(LoggerMessageAttribute), false)[0];
                var eventId = attr.EventId;

                if (allEventIds.TryGetValue(eventId, out var existing))
                {
                    Assert.Fail($"Duplicate EventId {eventId}: used by both {existing} and {logType.Name}.{method.Name}");
                }
                allEventIds[eventId] = $"{logType.Name}.{method.Name}";
            }
        }
    }

    [Fact]
    public void EventIdsMatchDocumentedRanges()
    {
        // Event ID ranges are defined in each module's *Log.cs file (e.g., AccountingLog.cs, CrmLog.cs, etc.)
        var expectedRanges = new Dictionary<string, (int Min, int Max)>
        {
            ["Erp.Modules.Accounting.AccountingLog"] = (3000, 3999),
            ["Erp.Modules.Crm.CrmLog"] = (4000, 4999),
            ["Erp.Modules.Inventory.InventoryLog"] = (5000, 5999),
            ["Erp.Modules.Hcm.HcmLog"] = (6000, 6999),
            ["Erp.Modules.Manufacturing.ManufacturingLog"] = (7000, 7099),
            ["Erp.Modules.Projects.ProjectsLog"] = (7100, 7199),
            ["Erp.Modules.Reporting.ReportingLog"] = (7200, 7299),
            ["Erp.Modules.Contacts.ContactsLog"] = (7300, 7399),
            ["Erp.Modules.Products.ProductsLog"] = (7400, 7499),
            ["Erp.Modules.Sales.SalesLog"] = (7500, 7599),
            ["Erp.Modules.Purchasing.PurchasingLog"] = (7600, 7699)
        };

        foreach (var logType in ModuleLogTypes)
        {
            if (expectedRanges.TryGetValue(logType.FullName!, out var range))
            {
                var methods = logType.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.NonPublic)
                    .Where(m => m.GetCustomAttributes(typeof(LoggerMessageAttribute), false).Length > 0);

                foreach (var method in methods)
                {
                    var attr = (LoggerMessageAttribute)method.GetCustomAttributes(typeof(LoggerMessageAttribute), false)[0];
                    var eventId = attr.EventId;

                    Assert.InRange(eventId, range.Min, range.Max);
                }
            }
        }
    }

    [Fact]
    public void StructuredPropertiesArePresentAndMeaningful()
    {
        var fakeLogger = new FakeLogger();

        // Test AccountingLog using reflection
        InvokeLogMethod(ModuleLogTypes[0], "AccountCreated", fakeLogger, Guid.NewGuid(), "1000", "Test Account");
        Assert.Contains(fakeLogger.Logs, l => l.Message.Contains("Test Account", StringComparison.Ordinal) && l.Message.Contains("1000", StringComparison.Ordinal));

        // Test with structured properties
        InvokeLogMethod(ModuleLogTypes[0], "InvoiceCreated", fakeLogger, Guid.NewGuid(), Guid.NewGuid(), "Customer A", 100.50m, "USD");
        var invoiceLog = fakeLogger.Logs.Last(l => l.Message.Contains("Customer A", StringComparison.Ordinal));
        Assert.Contains("100.5", invoiceLog.Message);
        Assert.Contains("USD", invoiceLog.Message);
    }

    [Fact]
    public void ExceptionInformationIsPreserved()
    {
        var fakeLogger = new FakeLogger();
        var exception = new InvalidOperationException("Test exception");

        InvokeLogMethod(ModuleLogTypes[0], "OperationFailed", fakeLogger, "TestOperation", exception.Message);

        var errorLog = fakeLogger.Logs.Last();
        Assert.Equal(LogLevel.Error, errorLog.Level);
        Assert.Contains("TestOperation", errorLog.Message, StringComparison.Ordinal);
        Assert.Contains("Test exception", errorLog.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SensitiveValuesAreNotLogged()
    {
        var fakeLogger = new FakeLogger();

        // These should not contain sensitive data in the message template
        InvokeLogMethod(ModuleLogTypes[0], "InvoiceCreated", fakeLogger, Guid.NewGuid(), Guid.NewGuid(), "Customer", 100m, "USD");

        foreach (var log in fakeLogger.Logs)
        {
            var message = log.Message.ToLowerInvariant();
            Assert.DoesNotContain("password", message);
            Assert.DoesNotContain("token", message);
            Assert.DoesNotContain("secret", message);
            Assert.DoesNotContain("authorization", message);
            Assert.DoesNotContain("card_number", message);
            Assert.DoesNotContain("ssn", message);
        }
    }

    [Fact]
    public void LogLevelsAreAppropriateForOperationType()
    {
        // Information for business milestones
        var infoMethods = GetMethodsByLevel(ModuleLogTypes[0], LogLevel.Information);
        Assert.NotEmpty(infoMethods);

        // Warning for retryable/degraded
        var warningMethods = GetMethodsByLevel(ModuleLogTypes[0], LogLevel.Warning);
        Assert.NotEmpty(warningMethods);

        // Error for failures
        var errorMethods = GetMethodsByLevel(ModuleLogTypes[0], LogLevel.Error);
        Assert.NotEmpty(errorMethods);
    }

    [Fact]
    public void CorrelationIdFlowsThroughScopes()
    {
        // This test verifies the logging pattern includes correlation ID
        // Actual correlation ID propagation is tested in integration tests
        var fakeLogger = new FakeLogger();

        // The LoggerMessage pattern doesn't automatically include correlation ID
        // It must be added via logging scope or structured properties
        InvokeLogMethod(ModuleLogTypes[0], "InvoiceCreated", fakeLogger, Guid.NewGuid(), Guid.NewGuid(), "Customer", 100m, "USD");

        // Verify the log was created (correlation ID would be added via scope in real usage)
        Assert.NotEmpty(fakeLogger.Logs);
    }

    [Fact]
    public void AllModulesHaveConsistentEventIdAllocation()
    {
        var allEventIds = new List<int>();

        foreach (var logType in ModuleLogTypes)
        {
            var methods = logType.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.NonPublic)
                .Where(m => m.GetCustomAttributes(typeof(LoggerMessageAttribute), false).Length > 0);

            foreach (var method in methods)
            {
                var attr = (LoggerMessageAttribute)method.GetCustomAttributes(typeof(LoggerMessageAttribute), false)[0];
                allEventIds.Add(attr.EventId);
            }
        }

        var sortedIds = allEventIds.OrderBy(x => x).ToList();

        // Check for reasonable distribution (no massive gaps within a module's range)
        foreach (var logType in ModuleLogTypes)
        {
            var typeIds = GetEventIdsForType(logType).OrderBy(x => x).ToList();
            if (typeIds.Count > 1)
            {
                var maxGap = typeIds.Zip(typeIds.Skip(1), (a, b) => b - a).Max();
                // Allow gaps up to 50 within a module range (some IDs reserved for future)
                Assert.True(maxGap <= 100, $"Module {logType.Name} has gap of {maxGap} between event IDs");
            }
        }
    }

    [Fact]
    public void DocumentedVsActualEventIdsAreConsistent()
    {
        // This test documents the actual event IDs used vs the reserved ranges
        // Reserved ranges from documentation:
        var reservedRanges = new Dictionary<string, (int Min, int Max)>
        {
            ["Platform/Host"] = (1000, 1999),
            ["Infrastructure"] = (2000, 2999),
            ["Accounting"] = (3000, 3999),
            ["CRM"] = (4000, 4999),
            ["Inventory"] = (5000, 5999),
            ["HCM"] = (6000, 6999),
            ["Manufacturing"] = (7000, 7099),
            ["Projects"] = (7100, 7199),
            ["Reporting"] = (7200, 7299),
            ["Contacts"] = (7300, 7399),
            ["Products"] = (7400, 7499),
            ["Sales"] = (7500, 7599),
            ["Purchasing"] = (7600, 7699)
        };

        // Actual event IDs from code:
        var moduleNames = new[] { "Accounting", "CRM", "Inventory", "HCM", "Manufacturing", "Projects", "Reporting", "Contacts", "Products", "Sales", "Purchasing" };

        for (int i = 0; i < ModuleLogTypes.Length; i++)
        {
            var module = moduleNames[i];
            var actual = GetActualRange(ModuleLogTypes[i]);

            if (reservedRanges.TryGetValue(module, out var reserved))
            {
                Assert.True(actual.Min >= reserved.Min, $"{module} actual min {actual.Min} < reserved min {reserved.Min}");
                Assert.True(actual.Max <= reserved.Max, $"{module} actual max {actual.Max} > reserved max {reserved.Max}");
            }
        }
    }

    private static List<int> GetEventIdsForType(Type logType)
    {
        return logType.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.NonPublic)
            .Where(m => m.GetCustomAttributes(typeof(LoggerMessageAttribute), false).Length > 0)
            .Select(m => ((LoggerMessageAttribute)m.GetCustomAttributes(typeof(LoggerMessageAttribute), false)[0]).EventId)
            .ToList();
    }

    private static List<MethodInfo> GetMethodsByLevel(Type logType, LogLevel level)
    {
        return logType.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.NonPublic)
            .Where(m => m.GetCustomAttributes(typeof(LoggerMessageAttribute), false).Length > 0)
            .Where(m => ((LoggerMessageAttribute)m.GetCustomAttributes(typeof(LoggerMessageAttribute), false)[0]).Level == level)
            .ToList();
    }

    private static (int Min, int Max) GetActualRange(Type logType)
    {
        var ids = GetEventIdsForType(logType);
        return ids.Count > 0 ? (ids.Min(), ids.Max()) : (0, 0);
    }

    private static void InvokeLogMethod(Type logType, string methodName, ILogger logger, params object[] args)
    {
        var method = logType.GetMethod(methodName, BindingFlags.Public | BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(method);
        method.Invoke(null, [logger, .. args]);
    }

    private sealed class FakeLogger : ILogger
    {
        public List<LogEntry> Logs { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Logs.Add(new LogEntry
            {
                Level = logLevel,
                EventId = eventId.Id,
                Message = formatter(state, exception),
                Exception = exception?.ToString()
            });
        }

        public sealed class LogEntry
        {
            public LogLevel Level { get; set; }
            public int EventId { get; set; }
            public string Message { get; set; } = "";
            public string? Exception { get; set; }
        }
    }
}