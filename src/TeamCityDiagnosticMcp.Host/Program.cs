using System.Net;
using System.Security.Authentication;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;
using ModelContextProtocol.Protocol;
using TeamCityDiagnosticMcp.Core;
using TeamCityDiagnosticMcp.Diagnostics;
using TeamCityDiagnosticMcp.TeamCity;

namespace TeamCityDiagnosticMcp.McpHost;

/// <summary>
/// Entry point. STDOUT is reserved exclusively for MCP protocol messages (SEC-045): every diagnostic, including
/// startup failures, is written to STDERR. Startup validation completes before the MCP transport starts.
/// </summary>
public static class Program
{
    private const int StartupFailureExitCode = 2;
    private const string ConfigVariable = "TEAMCITY_MCP_CONFIG";

    /// <summary>Process entry point.</summary>
    /// <param name="args">Optional <c>--config &lt;path&gt;</c>.</param>
    /// <returns>0 on clean shutdown, 2 when startup validation fails.</returns>
    public static async Task<int> Main(string[] args)
    {
        ServerConfiguration configuration;
        TeamCityCredentials credentials;
        try
        {
            var path = ResolveConfigPath(args);
            var allowInsecure = false;
#if DEBUG
            allowInsecure = Environment.GetEnvironmentVariable("TEAMCITY_MCP_ALLOW_INSECURE_HTTP") == "1";
#endif
            configuration = ConfigurationLoader.LoadFile(path, allowInsecure);
            credentials = TeamCityCredentials.FromEnvironment(Environment.GetEnvironmentVariable);
        }
        catch (StartupException ex)
        {
            await Console.Error.WriteLineAsync("teamcity-diagnostic-mcp: startup failed: " + ex.Message).ConfigureAwait(false);
            return StartupFailureExitCode;
        }

        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(args);
        builder.Logging.ClearProviders();
        builder.Logging.AddConsole(options =>
        {
            options.LogToStandardErrorThreshold = LogLevel.Trace;
            options.FormatterName = ConsoleFormatterNames.Json;
        });
        builder.Logging.SetMinimumLevel(LogLevel.Information);
        builder.Services.Configure<ConsoleLifetimeOptions>(o => o.SuppressStatusMessages = true);

        Register(builder.Services, configuration, credentials);

        using var host = builder.Build();
        try
        {
            using var startupTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            await host.Services.GetRequiredService<StartupInitializer>().InitializeAsync(startupTimeout.Token).ConfigureAwait(false);
        }
        catch (StartupException ex)
        {
            var sanitized = host.Services.GetRequiredService<ILogSanitizer>().SanitizeText(ex.Message);
            await Console.Error.WriteLineAsync("teamcity-diagnostic-mcp: startup failed: " + sanitized).ConfigureAwait(false);
            return StartupFailureExitCode;
        }
        catch (OperationCanceledException)
        {
            await Console.Error.WriteLineAsync("teamcity-diagnostic-mcp: startup failed: validation timed out.").ConfigureAwait(false);
            return StartupFailureExitCode;
        }
        catch (Exception ex)
        {
            await Console.Error.WriteLineAsync("teamcity-diagnostic-mcp: startup failed: unexpected " + ex.GetType().Name + ".").ConfigureAwait(false);
            return StartupFailureExitCode;
        }

        await host.RunAsync().ConfigureAwait(false);
        return 0;
    }

    /// <summary>Registers all services. Exposed for tests.</summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configuration">Validated configuration.</param>
    /// <param name="credentials">Credentials from the environment.</param>
    public static void Register(IServiceCollection services, ServerConfiguration configuration, TeamCityCredentials credentials)
    {
        services.AddSingleton(configuration);
        services.AddSingleton(configuration.Urls);
        services.AddSingleton(configuration.Limits);
        services.AddSingleton(credentials);
        services.AddSingleton<IClock, SystemClock>();
        services.AddSingleton<ICursorCodec>(sp => new HmacCursorCodec(sp.GetRequiredService<IClock>(), configuration.Limits));
        services.AddSingleton<ILogSanitizer>(_ => new LogSanitizer(new[] { credentials.Token }));
        services.AddSingleton<ResultSanitizer>();

        services.AddHttpClient("teamcity", client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                MaxConnectionsPerServer = configuration.Limits.MaxConcurrentRequests,
                SslOptions = { EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13 }
            })
            .SetHandlerLifetime(TimeSpan.FromMinutes(5));

        services.AddSingleton<ITeamCityTransport>(sp =>
        {
            var factory = sp.GetRequiredService<IHttpClientFactory>();
            return new TeamCityHttpClient(() => factory.CreateClient("teamcity"), configuration.Urls, credentials, configuration.Limits);
        });
        services.AddSingleton<ITeamCityGateway, TeamCityGateway>();
        services.AddSingleton<AllowlistHolder>();
        services.AddSingleton<IAllowlistAccessor>(sp => sp.GetRequiredService<AllowlistHolder>());
        services.AddSingleton<CapabilityHolder>();
        services.AddSingleton<ICapabilityAccessor>(sp => sp.GetRequiredService<CapabilityHolder>());
        services.AddSingleton<IBuildAuthorizationService, BuildAuthorizationService>();
        services.AddSingleton<BuildQueryService>();
        services.AddSingleton<IBuildDiagnosticsService, BuildDiagnosticsService>();
        services.AddSingleton<BuildSettingsService>();
        services.AddSingleton<BuildComparisonService>();
        services.AddSingleton<ToolExecutor>();
        services.AddSingleton<StartupInitializer>();

        services.AddMcpServer(options =>
            {
                options.ServerInfo = new Implementation
                {
                    Name = "teamcity-diagnostic-mcp",
                    Version = typeof(Program).Assembly.GetName().Version?.ToString() ?? "2.0.0"
                };
            })
            .WithStdioServerTransport()
            .WithTools<TeamCityTools>();
    }

    private static string ResolveConfigPath(string[] args)
    {
        string? path = null;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--config" && i + 1 < args.Length)
            {
                path = args[++i];
            }
            else
            {
                throw new StartupException("Unknown command-line argument. The only supported option is --config <path>.");
            }
        }

        path ??= Environment.GetEnvironmentVariable(ConfigVariable);
        path ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TeamCityDiagnosticMcp", "config.json");
        return path;
    }
}
