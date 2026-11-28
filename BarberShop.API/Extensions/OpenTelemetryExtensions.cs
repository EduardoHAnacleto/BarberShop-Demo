using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using StackExchange.Redis;

namespace BarberShop.API.Extensions;

public static class OpenTelemetryExtensions
{
    public static IServiceCollection AddObservability(
        this IServiceCollection services,
        IConfiguration configuration,
        IConnectionMultiplexer redis)
    {
        var resourceBuilder = ResourceBuilder
            .CreateDefault()
            .AddService(
                serviceName: "BarberShop.API",
                serviceVersion: "1.0.0");

        var otlpEndpoint = configuration["OpenTelemetry:OtlpEndpoint"]
            ?? "http://localhost:4317";

        // An explicitly empty endpoint turns OTLP export off (the Portfolio
        // demo has no collector). Previously an empty value made new Uri("")
        // throw at startup, so no existing configuration depends on it.
        var exportOtlp = !string.IsNullOrWhiteSpace(otlpEndpoint);

        services.AddOpenTelemetry()

            // ========================
            // TRACES
            // ========================
            .WithTracing(tracing => tracing
                .SetResourceBuilder(resourceBuilder)

                .AddAspNetCoreInstrumentation(options =>
                {
                    options.Filter = ctx =>
                        !ctx.Request.Path.StartsWithSegments("/metrics");
                })

                .AddHttpClientInstrumentation()
                .AddRedisInstrumentation(redis, options =>
                {
                    options.SetVerboseDatabaseStatements = true;
                })

                .AddSource("BarberShop.AppointmentsService")
                .AddSource("BarberShop.WorkersService")
                .AddSource("BarberShop.CustomersService")
                .AddSource("BarberShop.ServicesService")
                .AddSource("BarberShop.UsersService")
                .AddSource("BarberShop.WorkingHoursService")
                .AddSource("BarberShop.AuthService")

                .AddOtlpExporterIf(exportOtlp, otlpEndpoint))

            // ========================
            // METRICS
            // ========================
            .WithMetrics(metrics => metrics
                .SetResourceBuilder(resourceBuilder)
                .AddAspNetCoreInstrumentation()
                .AddRuntimeInstrumentation()
                .AddHttpClientInstrumentation()


                .AddMeter("BarberShop.AppointmentsService")
                .AddMeter("BarberShop.WorkersService")
                .AddMeter("BarberShop.UsersService")
                .AddMeter("BarberShop.ServicesService")
                .AddMeter("BarberShop.CustomersService")
                .AddMeter("BarberShop.AuthService")

                .AddPrometheusExporter()
                .AddOtlpExporterIf(exportOtlp, otlpEndpoint))

            // ========================
            // LOGS
            // ========================
            .WithLogging(logging => logging
                .SetResourceBuilder(resourceBuilder)
                .AddOtlpExporterIf(exportOtlp, otlpEndpoint));

        return services;
    }

    private static TracerProviderBuilder AddOtlpExporterIf(
        this TracerProviderBuilder builder, bool enabled, string endpoint)
        => enabled ? builder.AddOtlpExporter(o => o.Endpoint = new Uri(endpoint)) : builder;

    private static MeterProviderBuilder AddOtlpExporterIf(
        this MeterProviderBuilder builder, bool enabled, string endpoint)
        => enabled ? builder.AddOtlpExporter(o => o.Endpoint = new Uri(endpoint)) : builder;

    private static LoggerProviderBuilder AddOtlpExporterIf(
        this LoggerProviderBuilder builder, bool enabled, string endpoint)
        => enabled ? builder.AddOtlpExporter(o => o.Endpoint = new Uri(endpoint)) : builder;
}