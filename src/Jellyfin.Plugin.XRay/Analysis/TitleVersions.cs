using System.Globalization;
#if !NET10_0_OR_GREATER
using System.Reflection;
using System.Runtime.CompilerServices;
#endif
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Plugin.XRay.Analysis;

/// <summary>
/// Jellyfin can keep several files of one title, such as a 4K copy or another cut. Each is a library item of its own,
/// but only the main one is listed and is sure to have the cast and episode number.
/// </summary>
public static class TitleVersions
{
    private static readonly char[] _separators = [' ', '-', '_', '.', '[', ']'];

    /// <summary>The version that stands for the title: the item itself if it has only one.</summary>
    public static Video MainVersionOf(this ILibraryManager libraryManager, Video item)
    {
        // Files in one folder belong to the main one there, which an admin may have grouped with another title in turn.
        var local = libraryManager.OwnerOf(item);
#if NET10_0_OR_GREATER
        var linked = local.PrimaryVersionId ?? Guid.Empty;
#else
        var linked = PrimaryVersionOf(local);
#endif
        return Find(libraryManager, linked) ?? local;
    }

    /// <summary>The main file in the same folder, whose library and rating also apply to this one.</summary>
    public static Video OwnerOf(this ILibraryManager libraryManager, Video item) => Find(libraryManager, item.OwnerId) ?? item;

    /// <summary>Every version of the title an item belongs to, the main one first.</summary>
    public static IReadOnlyList<Video> VersionsOf(this ILibraryManager libraryManager, Video item)
    {
        var main = libraryManager.MainVersionOf(item);
        return new[] { main }
            .Concat(LinkedTo(libraryManager, main))
            .SelectMany(version => LocalIds(libraryManager, version).Select(libraryManager.GetItemById<Video>).Prepend(version))
            .OfType<Video>()
            .DistinctBy(version => version.Id)
            .ToList();
    }

    /// <summary>Puts each title's other versions right after it.</summary>
    public static IEnumerable<Video> WithOtherVersions(this ILibraryManager libraryManager, IReadOnlyList<Video> titles)
    {
#if NET10_0_OR_GREATER
        // Asking about every title by itself would take a database query each.
        var several = libraryManager.GetItemIdsWithAlternateVersions(titles.Select(t => t.Id).ToList());
        return titles.SelectMany(t => several.Contains(t.Id) ? libraryManager.VersionsOf(t) : [t]).DistinctBy(t => t.Id);
#else
        return titles.SelectMany(libraryManager.VersionsOf).DistinctBy(t => t.Id);
#endif
    }

    /// <summary>The title's name, and which version it is if there are several.</summary>
    public static string Describe(this ILibraryManager libraryManager, Video item)
    {
        var main = libraryManager.MainVersionOf(item);
        var title = main is Episode episode
            ? string.Create(CultureInfo.InvariantCulture, $"{episode.SeriesName} S{episode.ParentIndexNumber:00}E{episode.IndexNumber:00}")
            : main.Name;
        return main.Id == item.Id ? title : $"{title} ({VersionName(item.Path, main.Path)})";
    }

    /// <summary>What sets a file's name apart: "Film (2001) - 4K.mkv" in the folder "Film (2001)" is the version "4K".</summary>
    private static string VersionName(string path, string mainPath)
    {
        var file = Path.GetFileNameWithoutExtension(path);
        var folder = Path.GetFileName(Path.GetDirectoryName(path)) ?? string.Empty;
        var shared = file.StartsWith(folder, StringComparison.OrdinalIgnoreCase)
            ? folder.Length
            : file.AsSpan().CommonPrefixLength(Path.GetFileNameWithoutExtension(mainPath));

        // Back to the start of a word, so that 1080p next to 10bit does not become 80p.
        while (shared > 0 && shared < file.Length && !_separators.Contains(file[shared]) && !_separators.Contains(file[shared - 1]))
        {
            shared--;
        }

        var rest = file[shared..].Trim(_separators);
        return rest.Length > 0 ? rest : file;
    }

    private static Video? Find(ILibraryManager libraryManager, Guid id) => id == Guid.Empty ? null : libraryManager.GetItemById<Video>(id);

#if NET10_0_OR_GREATER
    private static IEnumerable<Video> LinkedTo(ILibraryManager libraryManager, Video item) => libraryManager.GetLinkedAlternateVersions(item);

    private static IEnumerable<Guid> LocalIds(ILibraryManager libraryManager, Video item) => libraryManager.GetLocalAlternateVersionIds(item);
#else
    // Jellyfin 12.0 to 12.3 install this build too: the one for Jellyfin 12 needs 12.4. Jellyfin 12 keeps PrimaryVersionId
    // as a Guid? rather than text and moved the lists of versions from Video to ILibraryManager, so this build looks them
    // up when it runs instead of calling them directly, which would fail with MissingMethodException there.
    private static readonly PropertyInfo? _primaryVersionId = typeof(Video).GetProperty(nameof(Video.PrimaryVersionId));
    private static readonly MethodInfo? _linkedTo = typeof(ILibraryManager).GetMethod("GetLinkedAlternateVersions", [typeof(Video)]);
    private static readonly MethodInfo? _localIds = typeof(ILibraryManager).GetMethod("GetLocalAlternateVersionIds", [typeof(Video)]);

    private static Guid PrimaryVersionOf(Video item) => _primaryVersionId?.GetValue(item) switch
    {
        Guid id => id,
        string text when Guid.TryParse(text, out var id) => id,
        _ => Guid.Empty,
    };

    private static IEnumerable<Video> LinkedTo(ILibraryManager libraryManager, Video item) =>
        _linkedTo is null ? LinkedToOnVideo(item) : (IEnumerable<Video>)_linkedTo.Invoke(libraryManager, [item])!;

    private static IEnumerable<Guid> LocalIds(ILibraryManager libraryManager, Video item) =>
        _localIds is null ? LocalIdsOnVideo(item) : (IEnumerable<Guid>)_localIds.Invoke(libraryManager, [item])!;

    // Kept apart, so that these Jellyfin 10.11 calls are compiled only when they are made.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static IEnumerable<Video> LinkedToOnVideo(Video item) => item.GetLinkedAlternateVersions();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static IEnumerable<Guid> LocalIdsOnVideo(Video item) => item.GetLocalAlternateVersionIds();
#endif
}
