using System.Diagnostics;
using System.Threading.RateLimiting;
using System.Net;
using System.Security.Claims;
using Erp.Abstractions.Context;
using Erp.Abstractions.Modules;
using Erp.Infrastructure;
using Erp.Infrastructure.Observability;
using Erp.ModuleSystem;
using Erp.Modules.Sample;
using Erp.Modules.Contacts;
using Erp.Modules.Products;
using Erp.Modules.Crm;
using Erp.Modules.Sales;
using Erp.Modules.Purchasing;
using Erp.Modules.Inventory;
using Erp.Modules.Accounting;
using Erp.Modules.Reporting;
using Erp.Modules.Hcm;
using Erp.Modules.Manufacturing;
using Erp.Modules.Projects;
using Erp.Web;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using OpenTelemetry.Exporter;
using OpenTelemetry.Exporter.OpenTelemetryProtocol;
using OpenTelemetry;
using Erp.Infrastructure.Operations;
using Npgsql;

namespace Erp.Host.Hosting;

public static class HostApplicationExtensions
{
    public static ModuleComposition AddErpHost(this WebApplicationBuilder builder)
    {
        builder.Logging.ClearProviders();
        builder.Logging.AddJsonConsole();

        var keyPath = Path.GetFullPath(
            builder.Configuration["DataProtection:KeysPath"] ?? ".erp/keys",
            builder.Environment.ContentRootPath);
        Directory.CreateDirectory(keyPath);
        builder.Services.AddDataProtection()
            .SetApplicationName("OpenErp")
            .PersistKeysToFileSystem(new DirectoryInfo(keyPath));
        builder.Services.AddProblemDetails();
        builder.Services.AddOpenApi();
        builder.Services.AddSwaggerGen(options =>
        {
            options.SwaggerDoc("v1", new()
            {
                Title = "Open ERP API",
                Version = "v1",
                Description = "HTTP API for the Open ERP platform and installed modules. Authenticate through the web login before trying protected endpoints."
            });
        });
        builder.Services.AddErpWeb();
        builder.Services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            options.ForwardLimit = 2;
            options.RequireHeaderSymmetry = true;
            foreach (var value in builder.Configuration.GetSection("ReverseProxy:KnownProxies").Get<string[]>() ?? [])
                if (IPAddress.TryParse(value, out var address)) options.KnownProxies.Add(address);
        });
        builder.Services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 600,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0
                    }));
            options.AddPolicy("login", context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 5,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0
                    }));
        });

        // Configure HSTS for production
        if (!builder.Environment.IsDevelopment())
        {
            builder.Services.AddHsts(options =>
            {
                options.MaxAge = TimeSpan.FromDays(365); // 1 year
                options.IncludeSubDomains = true;
                options.Preload = true;
            });
        }

        var modules = builder.Services.AddErpModules(
            builder.Configuration, typeof(SampleModule).Assembly, typeof(ContactsModule).Assembly,
            typeof(ProductsModule).Assembly, typeof(CrmModule).Assembly, typeof(SalesModule).Assembly, typeof(PurchasingModule).Assembly, typeof(InventoryModule).Assembly, typeof(AccountingModule).Assembly, typeof(ReportingModule).Assembly, typeof(HcmModule).Assembly, typeof(ManufacturingModule).Assembly, typeof(ProjectsModule).Assembly);

        // Register PayWay health check after Accounting module is available
        builder.Services.AddHealthChecks()
            .AddCheck<Erp.Modules.Accounting.PayWayHealthCheck>("payway", tags: ["degraded"], timeout: TimeSpan.FromSeconds(3));

        modules.Permissions.Add(new(PlatformPermissions.OrganizationRead, "View organization context", "erp.platform"));
        modules.Permissions.Add(new(PlatformPermissions.OrganizationManage, "Create and manage companies", "erp.platform"));
        modules.Permissions.Add(new(PlatformPermissions.SecurityManage, "Manage roles and permissions", "erp.platform"));
        modules.Permissions.Add(new(PlatformPermissions.AuditRead, "Read audit history", "erp.platform"));
        modules.Permissions.Add(new(PlatformPermissions.CurrencyManage, "Manage company currencies and exchange rates", "erp.platform"));
        modules.Permissions.Add(new(PlatformPermissions.AttachmentRead, "Read file attachments", "erp.platform"));
        modules.Permissions.Add(new(PlatformPermissions.AttachmentManage, "Upload file attachments", "erp.platform"));
        modules.Permissions.Add(new(PlatformPermissions.ModuleManage, "Manage trusted server modules", "erp.platform"));
        modules.Permissions.Add(new(PlatformPermissions.OperationsManage, "Recover failed work and clean up completed operational history", "erp.platform"));
        modules.Navigation.Add(new("Organization", "/organization", "Administration", 20, PlatformPermissions.OrganizationRead));
        modules.Navigation.Add(new("Users and access", "/administration/users", "Administration", 21, PlatformPermissions.SecurityManage));
        modules.Navigation.Add(new("Roles and permissions", "/administration/roles", "Administration", 22, PlatformPermissions.SecurityManage));
        modules.Navigation.Add(new("Module manager", "/administration/modules", "Administration", 23, PlatformPermissions.ModuleManage));
        modules.Navigation.Add(new("Queue recovery", "/administration/queues", "Administration", 24, PlatformPermissions.OperationsManage));
        modules.Navigation.Add(new("Data maintenance", "/administration/data-maintenance", "Administration", 25, PlatformPermissions.OperationsManage));
        modules.Navigation.Add(new("Getting started", "/help", "Help", 200));
        modules.Navigation.Add(new("About", "/about", "Help", 201));
        var externalModulePath = Path.GetFullPath(
            builder.Configuration["Modules:ExternalPath"] ?? "modules/external",
            builder.Environment.ContentRootPath);
        var trustedKeysPath = Path.GetFullPath(
            builder.Configuration["Modules:Trust:TrustedKeysPath"] ?? ".erp/trusted-publishers",
            builder.Environment.ContentRootPath);
        var trustedKeys = Directory.Exists(trustedKeysPath)
            ? Directory.GetFiles(trustedKeysPath, "*.pem", SearchOption.TopDirectoryOnly)
                .ToDictionary(path => Path.GetFileNameWithoutExtension(path), File.ReadAllText, StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var trustPolicy = new ModuleTrustPolicy(
            builder.Configuration.GetValue("Modules:Trust:RequireSignatures", false), trustedKeys);
        builder.Services.AddSingleton<IModulePackageManager>(new ModulePackageManager(new ModuleManifestParser(), externalModulePath, trustPolicy));
        builder.Services.AddErpInfrastructure(builder.Configuration, modules.Permissions);
        builder.Services.AddScoped<Microsoft.AspNetCore.Components.Authorization.AuthenticationStateProvider, Erp.Web.Security.RevalidatingAuthenticationStateProvider>();

        // Configure OpenTelemetry with comprehensive observability
        ConfigureOpenTelemetry(builder);
        return modules;
    }

    private static void ConfigureOpenTelemetry(WebApplicationBuilder builder)
    {
        var otelSection = builder.Configuration.GetSection("OpenTelemetry");
        var serviceName = otelSection["ServiceName"] ?? "Erp.Host";
        var environment = builder.Environment.EnvironmentName;
        var version = typeof(HostApplicationExtensions).Assembly.GetName().Version?.ToString() ?? "unknown";

        var samplingRatio = builder.Environment.IsDevelopment()
            ? 1.0
            : otelSection.GetValue("SamplingRatio", 0.1);

        var otlpEndpoint = otelSection["Endpoint"];
        var otlpProtocol = otelSection["Protocol"] ?? "Grpc";
        var otlpHeaders = otelSection.GetSection("Headers").Get<Dictionary<string, string>>() ?? new();
        var otlpTimeout = TimeSpan.FromSeconds(otelSection.GetValue("TimeoutSeconds", 10));
        var maxQueueSize = otelSection.GetValue("MaxQueueSize", 2048);
        var maxBatchSize = otelSection.GetValue("MaxBatchSize", 512);
        var scheduleDelay = TimeSpan.FromMilliseconds(otelSection.GetValue("ScheduleDelayMilliseconds", 5000));

        builder.Services.AddOpenTelemetry()
            .ConfigureResource(resource => resource
                .AddService(serviceName, serviceVersion: version)
                .AddAttributes(new Dictionary<string, object>
                {
                    ["deployment.environment"] = environment,
                    ["service.namespace"] = "erp",
                }))
            .WithTracing(tracing =>
            {
                tracing.SetSampler(new TraceIdRatioBasedSampler(samplingRatio));

                tracing.AddAspNetCoreInstrumentation(options =>
                {
                    options.RecordException = true;
                    options.Filter = ctx => !IsHealthCheckRequest(ctx.Request);
                    options.EnrichWithHttpRequest = (activity, request) =>
                    {
                        activity.SetTag("erp.correlation_id", request.Headers["X-Correlation-ID"].ToString());
                        activity.SetTag("http.request.header.x-correlation-id", request.Headers["X-Correlation-ID"].ToString());
                    };
                    options.EnrichWithHttpResponse = (activity, response) =>
                    {
                        activity.SetTag("http.response.header.x-correlation-id", response.Headers["X-Correlation-ID"].ToString());
                    };
                })
                .AddHttpClientInstrumentation(options =>
                {
                    options.RecordException = true;
                    options.EnrichWithHttpRequestMessage = (activity, request) =>
                    {
                        // Redact sensitive headers
                        RedactSensitiveHeaders(activity, request.Headers);
                        // Redact query parameters from URL
                        if (request.RequestUri != null)
                        {
                            activity.SetTag("http.url", RedactUrlQuery(request.RequestUri));
                        }
                    };
                    options.EnrichWithHttpResponseMessage = (activity, response) =>
                    {
                        RedactSensitiveHeaders(activity, response.Headers);
                    };
                })
                .AddNpgsql()
                .AddSource(ActivitySources.Accounting.Name)
                .AddSource(ActivitySources.Crm.Name)
                .AddSource(ActivitySources.Inventory.Name)
                .AddSource(ActivitySources.Hcm.Name)
                .AddSource(ActivitySources.Manufacturing.Name)
                .AddSource(ActivitySources.Projects.Name)
                .AddSource(ActivitySources.Reporting.Name)
                .AddSource(ActivitySources.Contacts.Name)
                .AddSource(ActivitySources.Products.Name)
                .AddSource(ActivitySources.Sales.Name)
                .AddSource(ActivitySources.Purchasing.Name)
                .AddSource("Erp.Operations") // Background jobs and outbox
                .AddProcessor(new RedactionProcessor())
                .AddOtlpExporter(ConfigureOtlpTraceExporter);
            })
            .WithMetrics(metrics =>
            {
                metrics.AddHttpClientInstrumentation()
                .AddRuntimeInstrumentation()
                .AddNpgsqlInstrumentation()
                .AddMeter(QueueMetricsCollector.MeterName)
                .AddMeter(Meters.Accounting.Name)
                .AddMeter(Meters.Crm.Name)
                .AddMeter(Meters.Inventory.Name)
                .AddMeter(Meters.Hcm.Name)
                .AddMeter(Meters.Manufacturing.Name)
                .AddMeter(Meters.Projects.Name)
                .AddMeter(Meters.Reporting.Name)
                .AddMeter(Meters.Contacts.Name)
                .AddMeter(Meters.Products.Name)
                .AddMeter(Meters.Sales.Name)
                .AddMeter(Meters.Purchasing.Name)
                .AddMeter(Meters.BackgroundJobs.Name)
                .AddMeter(Meters.Platform.Name)
                .AddOtlpExporter(ConfigureOtlpMetricExporter);
            });

        // Register shutdown flush for telemetry
        builder.Services.AddHostedService<TelemetryFlushService>();

        void ConfigureOtlpTraceExporter(OtlpExporterOptions options)
        {
            ConfigureOtlpExporterCommon(options);
        }

        void ConfigureOtlpMetricExporter(OtlpExporterOptions options)
        {
            ConfigureOtlpExporterCommon(options);
        }

        void ConfigureOtlpExporterCommon(OtlpExporterOptions options)
        {
            if (!string.IsNullOrWhiteSpace(otlpEndpoint))
            {
                options.Endpoint = new Uri(otlpEndpoint);
                options.Protocol = Enum.Parse<OtlpExportProtocol>(otlpProtocol, true);
                // Headers is a string in 1.12.0: "key1=value1,key2=value2"
                if (otlpHeaders.Count > 0)
                {
                    options.Headers = string.Join(",", otlpHeaders.Select(h => $"{h.Key}={h.Value}"));
                }
                // Timeout is not available on OtlpExporterOptions in 1.12.0
            }
            else if (builder.Environment.IsDevelopment())
            {
                // Default to local collector in development
                options.Endpoint = new Uri("http://localhost:4317");
                options.Protocol = OtlpExportProtocol.Grpc;
            }
        }

        static bool IsHealthCheckRequest(HttpRequest request)
        {
            return request.Path.StartsWithSegments("/health");
        }

        static void RedactSensitiveHeaders(Activity activity, IEnumerable<KeyValuePair<string, IEnumerable<string>>> headers)
        {
            var sensitiveHeaders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "Authorization", "Cookie", "Set-Cookie", "X-Api-Key", "X-Auth-Token",
                "Proxy-Authorization", "WWW-Authenticate", "Authentication"
            };

            foreach (var header in headers)
            {
                if (sensitiveHeaders.Contains(header.Key))
                {
                    activity.SetTag($"http.request.header.{header.Key.ToLowerInvariant()}", "[REDACTED]");
                }
            }
        }

        static string RedactUrlQuery(Uri uri)
        {
            // Keep only scheme, host, port, and path; strip query and fragment
            var builder = new UriBuilder(uri)
            {
                Query = "",
                Fragment = ""
            };
            return builder.Uri.ToString();
        }
    }

    public static WebApplication UseErpHost(this WebApplication app)
    {
        app.UseForwardedHeaders();

        // HSTS is configured in AddErpHost and applied via middleware
        if (!app.Environment.IsDevelopment())
        {
            app.UseHsts();
        }

        // Add CSP nonce middleware early in the pipeline
        app.UseMiddleware<CspNonceMiddleware>();

        app.Use(async (context, next) =>
        {
            const string correlationHeader = "X-Correlation-ID";
            var supplied = context.Request.Headers[correlationHeader].ToString();
            if (SecurityHeaderPolicy.IsSafeCorrelationId(supplied)) context.TraceIdentifier = supplied;
            context.Response.OnStarting(() =>
            {
                context.Response.Headers[correlationHeader] = context.TraceIdentifier;
                SecurityHeaderPolicy.Apply(context.Response.Headers, context);
                return Task.CompletedTask;
            });
            await next(context);
        });
        app.UseExceptionHandler(handler => handler.Run(context => HandleExceptionAsync(app, context)));
        app.UseStatusCodePages();
        app.UseHttpsRedirection();
        app.UseStaticFiles();
        app.UseRouting();
        app.UseRateLimiter();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseAntiforgery();
        return app;
    }

    private static async Task HandleExceptionAsync(WebApplication app, HttpContext context)
    {
        var exception = context.Features.Get<IExceptionHandlerFeature>()?.Error;
        var statusCode = exception is BadHttpRequestException badRequest
            ? badRequest.StatusCode
            : StatusCodes.Status500InternalServerError;
        if (statusCode >= StatusCodes.Status500InternalServerError)
        {
            HostLog.UnhandledRequest(app.Logger, context.TraceIdentifier, exception?.GetType().Name ?? "Unknown");
        }

        var title = statusCode < StatusCodes.Status500InternalServerError
            ? "The request is invalid."
            : "An unexpected error occurred.";
        await Results.Problem(title: title, statusCode: statusCode, extensions: new Dictionary<string, object?>
        {
            ["traceId"] = context.TraceIdentifier
        }).ExecuteAsync(context);
    }
}
