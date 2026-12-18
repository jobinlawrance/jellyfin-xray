using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.XRay.Web;

/// <summary>What File Transformation passes in: the page as it stands.</summary>
public class PageContents
{
    public string? Contents { get; set; }
}

/// <summary>Adds the overlay script to the web client through the File Transformation plugin.</summary>
public class OverlayInjector(ILogger<OverlayInjector> logger) : IHostedService
{
    public static string AddScript(PageContents page)
    {
        // Relative to /web/, so a server behind a base URL works too.
        var version = typeof(OverlayInjector).Assembly.GetName().Version;
        return (page.Contents ?? string.Empty).Replace(
            "</body>",
            $"<script defer src=\"../XRay/client.js?v={version}\"></script></body>",
            StringComparison.Ordinal);
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        // Plugins load in separate contexts, so File Transformation can only be reached by reflection.
        var register = AssemblyLoadContext.All
            .SelectMany(context => context.Assemblies)
            .FirstOrDefault(assembly => assembly.GetName().Name == "Jellyfin.Plugin.FileTransformation")?
            .GetType("Jellyfin.Plugin.FileTransformation.PluginInterface")?
            .GetMethod("RegisterTransformation");
        if (register?.GetParameters() is not [var parameter]
            || parameter.ParameterType.GetMethod("Parse", [typeof(string)]) is not { } parse)
        {
            logger.LogWarning("The File Transformation plugin is missing, so X-Ray cannot appear in the web player. Install it and restart.");
            return Task.CompletedTask;
        }

        var payload = JsonSerializer.Serialize(new
        {
            id = Plugin.Instance!.Id,
            // Exactly the name, as other plugins give it: once any plugin does, File Transformation skips every pattern.
            fileNamePattern = "index.html",
            callbackAssembly = typeof(OverlayInjector).Assembly.FullName,
            callbackClass = typeof(OverlayInjector).FullName,
            callbackMethod = nameof(AddScript)
        });
        try
        {
            register.Invoke(null, [parse.Invoke(null, [payload])]);
        }
        catch (TargetInvocationException ex)
        {
            logger.LogError(ex.InnerException, "File Transformation refused the X-Ray overlay");
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
