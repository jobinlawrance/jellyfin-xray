namespace XRay.Core.Models;

/// <summary>What happens to a title's faces to bring a result up to date.</summary>
public enum FaceUpdate
{
    None,

    /// <summary>Name the saved faces again.</summary>
    Rename,

    /// <summary>Group and name again from the kept analysis data.</summary>
    Reconclude,

    /// <summary>Look at the kept frames again with the current models.</summary>
    Redetect,

    /// <summary>Read the video again; the admin has agreed.</summary>
    Reanalyse,

    /// <summary>Needs the video read again, which waits for the admin.</summary>
    AwaitingApproval
}

/// <summary>
/// How one title catches up with every improvement since it was analysed, in one pass: the costliest need among
/// them decides, and covers the cheaper ones.
/// </summary>
/// <param name="Relisten">Voices are learned again. Faces that change drop their voices anyway.</param>
/// <param name="Pending">The improvements this brings to the title.</param>
public sealed record TitleUpdate(FaceUpdate Faces, bool Relisten, IReadOnlyList<Improvement> Pending)
{
    public static TitleUpdate Nothing { get; } = new(FaceUpdate.None, false, []);

    /// <summary>Whether a run does anything without the admin.</summary>
    public bool IsAutomatic => Faces is FaceUpdate.Rename or FaceUpdate.Reconclude or FaceUpdate.Redetect or FaceUpdate.Reanalyse || Relisten;
}

public static class ImprovementPlanner
{
    /// <param name="improvements">All improvements known, possibly including newer versions' to say what they would do.</param>
    /// <param name="level">The result's <see cref="XRayDocument.Level"/>.</param>
    /// <param name="voicesLevel">Its <see cref="XRayVoices.Level"/>, or null without voices.</param>
    /// <param name="canRename">The result saved its faces' signatures (version 0.1.8 or newer).</param>
    /// <summary>Works out what bringing a result up to date takes.</summary>
    /// <param name="hasKeptData">The analysis data of the title was kept.</param>
    /// <param name="hasKeptFrames">Its frames were kept.</param>
    /// <param name="approvedLevel">The admin agreed to read the video again for improvements up to this level.</param>
    /// <param name="useVoices">Voices are turned on.</param>
    public static TitleUpdate Plan(
        IReadOnlyList<Improvement> improvements,
        int level,
        int? voicesLevel,
        bool canRename,
        bool hasKeptData,
        bool hasKeptFrames,
        int approvedLevel,
        bool useVoices)
    {
        var forFaces = improvements.Where(i => i.Needs != ImprovementNeeds.Voices && i.Level > level).ToList();
        var forVoices = useVoices && voicesLevel is { } heard
            ? improvements.Where(i => i.Needs == ImprovementNeeds.Voices && i.Level > heard).ToList()
            : [];
        if (forFaces.Count == 0 && forVoices.Count == 0)
        {
            return TitleUpdate.Nothing;
        }

        var need = forFaces.Count == 0 ? (ImprovementNeeds?)null : forFaces.Max(i => i.Needs);
        if (need == ImprovementNeeds.Names && !canRename)
        {
            need = ImprovementNeeds.Faces;
        }

        // Kept frames can stand in for kept analysis data: looking at them again gives it anew.
        if (need == ImprovementNeeds.Faces && !hasKeptData)
        {
            need = ImprovementNeeds.Frames;
        }

        if (need == ImprovementNeeds.Frames && !hasKeptFrames)
        {
            need = ImprovementNeeds.Video;
        }

        var faces = need switch
        {
            null => FaceUpdate.None,
            ImprovementNeeds.Names => FaceUpdate.Rename,
            ImprovementNeeds.Faces => FaceUpdate.Reconclude,
            ImprovementNeeds.Frames => FaceUpdate.Redetect,
            _ => approvedLevel >= forFaces.Max(i => i.Level) ? FaceUpdate.Reanalyse : FaceUpdate.AwaitingApproval
        };

        // New faces bring new voices, so listening separately is only for faces left as they are.
        var relisten = forVoices.Count > 0 && faces is FaceUpdate.None or FaceUpdate.AwaitingApproval;
        return new TitleUpdate(faces, relisten, forFaces.Concat(forVoices).OrderBy(i => i.Level).ToList());
    }
}
