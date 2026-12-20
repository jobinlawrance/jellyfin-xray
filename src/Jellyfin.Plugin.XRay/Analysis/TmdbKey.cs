using System.Xml;
using System.Xml.Linq;
using Jellyfin.Plugin.XRay.Configuration;
using MediaBrowser.Common.Configuration;

namespace Jellyfin.Plugin.XRay.Analysis;

/// <summary>Finds the admin's TMDB key. Jellyfin's own built-in key is not ours to use.</summary>
public class TmdbKey(IApplicationPaths paths)
{
    /// <summary>The key from the X-Ray settings, or else the one entered in the TMDb plugin, or null.</summary>
    public string? Find(PluginConfiguration settings)
        => string.IsNullOrWhiteSpace(settings.TmdbKey) ? FromTmdbPlugin() : settings.TmdbKey.Trim();

    private string? FromTmdbPlugin()
    {
        // Read from its file, as another plugin's types cannot be referenced.
        var path = Path.Combine(paths.PluginConfigurationsPath, "Jellyfin.Plugin.Tmdb.xml");
        try
        {
            var key = File.Exists(path) ? XDocument.Load(path).Root?.Element("TmdbApiKey")?.Value.Trim() : null;
            return string.IsNullOrEmpty(key) ? null : key;
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
