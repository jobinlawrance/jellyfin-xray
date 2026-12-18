using Jellyfin.Plugin.XRay.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.XRay;

public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    public static Plugin? Instance { get; private set; }

    public static PluginConfiguration Settings => Instance?.Configuration ?? new PluginConfiguration();

    public override string Name => "X-Ray";

    public override string Description => "Shows who is on screen, worked out on this server.";

    public override Guid Id => new("4ad3cb05-0b52-4a3c-93a5-6f0f1a0c7f0e");

    public IEnumerable<PluginPageInfo> GetPages() =>
    [
        new PluginPageInfo { Name = Name, EmbeddedResourcePath = $"{typeof(Plugin).Namespace}.Configuration.config.html" },
        new PluginPageInfo
        {
            Name = "XRayProgress",
            DisplayName = Name,
            EmbeddedResourcePath = $"{typeof(Plugin).Namespace}.Configuration.progress.html",
            EnableInMainMenu = true,
            MenuIcon = "face"
        }
    ];
}
