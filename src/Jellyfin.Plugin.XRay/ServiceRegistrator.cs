using Jellyfin.Plugin.XRay.Analysis;
using Jellyfin.Plugin.XRay.Corrections;
using Jellyfin.Plugin.XRay.Web;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.XRay;

/// <summary>Jellyfin finds this class by its interface at startup.</summary>
public class ServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<ResultStore>();
        serviceCollection.AddSingleton<AnalysisStatus>();
        serviceCollection.AddSingleton<CorrectionService>();
        serviceCollection.AddSingleton<CastFinder>();
        serviceCollection.AddSingleton<TmdbKey>();
        serviceCollection.AddSingleton<TrickplayFinder>();
        serviceCollection.AddSingleton<SkipFinder>();
        serviceCollection.AddSingleton<LibraryOverview>();
        serviceCollection.AddSingleton<ImprovementFeed>();
        serviceCollection.AddSingleton<AnalysisQueue>();
        serviceCollection.AddSingleton<PlaybackThrottle>();
        serviceCollection.AddSingleton<DiagnosticsReport>();
        serviceCollection.AddHostedService<OverlayInjector>();
    }
}
