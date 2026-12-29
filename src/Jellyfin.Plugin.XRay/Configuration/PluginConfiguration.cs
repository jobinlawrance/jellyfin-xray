using MediaBrowser.Model.Plugins;
using XRay.Core;
using XRay.Core.Selection;

namespace Jellyfin.Plugin.XRay.Configuration;

public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>Libraries to analyse. Empty until an admin opts some in.</summary>
    public Guid[] LibraryIds { get; set; } = [];

    /// <summary>Use the GPU when a usable one is found.</summary>
    public bool UseGpu { get; set; } = true;

    /// <summary>What analysis does while someone is watching: pause by default, so playback and transcoding come first.</summary>
    public WatchingMode WhileWatching { get; set; } = WatchingMode.Pause;

    /// <summary>
    /// Beta: learn each actor's voice from the faces and keep people listed while they talk off screen. Off by default
    /// until tested on more titles.
    /// </summary>
    public bool UseVoices { get; set; }

    /// <summary>
    /// Keep what was seen in each title (faces and scenes, about 15 MB a film) after its analysis, so a newer version's
    /// improvements reach it without reading the video again.
    /// </summary>
    public bool KeepAnalysisData { get; set; } = true;

    /// <summary>
    /// Keep the frames looked at in each title (about 75-150 MB a film, in the server's data folder, never shown to
    /// anyone), so newer models reach it without reading the video again.
    /// </summary>
    public bool KeepFrames { get; set; } = true;

    /// <summary>
    /// Read the list of improvements published with the latest release, to say what updating X-Ray would bring.
    /// Downloads one small file a day from GitHub, sending nothing.
    /// </summary>
    public bool CheckForImprovements { get; set; } = true;

    /// <summary>The admin agreed to read the video of analysed titles again for improvements up to this level.</summary>
    public int ApprovedLevel { get; set; }

    /// <summary>The admin's TMDB key, for more portraits. Empty to use the TMDb plugin's, if it has one.</summary>
    public string TmdbKey { get; set; } = string.Empty;

    /// <summary>Matches less certain than this (0 to 1) are hidden from viewers.</summary>
    public double MinConfidence { get; set; } = 0.4;

    /// <summary>Titles with any of these tags (or whose series has them) are not analysed.</summary>
    public string[] SkipTags { get; set; } = [];

    /// <summary>Titles with any of these tags get only the audio analysed, once voice matching exists; until then, none.</summary>
    public string[] VoiceOnlyTags { get; set; } = [];

    /// <summary>Like <see cref="SkipTags"/>, by genre.</summary>
    public string[] SkipGenres { get; set; } = [];

    /// <summary>Like <see cref="VoiceOnlyTags"/>, by genre.</summary>
    public string[] VoiceOnlyGenres { get; set; } = [];

    /// <summary>Films and shows (a show covering its episodes) that are not analysed.</summary>
    public Guid[] SkipTitleIds { get; set; } = [];

    /// <summary>Films and shows that get only the audio analysed, like <see cref="VoiceOnlyTags"/>.</summary>
    public Guid[] VoiceOnlyTitleIds { get; set; } = [];

    public TitleRules Rules() => new(SkipTags, VoiceOnlyTags, SkipGenres, VoiceOnlyGenres, SkipTitleIds, VoiceOnlyTitleIds);
}
