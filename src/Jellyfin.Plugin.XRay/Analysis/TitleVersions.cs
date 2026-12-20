using System.Globalization;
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
        var linked = Guid.TryParse(local.PrimaryVersionId, out var id) ? id : Guid.Empty;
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
    private static IEnumerable<Video> LinkedTo(ILibraryManager libraryManager, Video item) => item.GetLinkedAlternateVersions();

    private static IEnumerable<Guid> LocalIds(ILibraryManager libraryManager, Video item) => item.GetLocalAlternateVersionIds();
#endif
}
