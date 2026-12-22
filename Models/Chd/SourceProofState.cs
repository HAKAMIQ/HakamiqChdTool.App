namespace HakamiqChdTool.App.Models.Chd;

/// <summary>What is known about the source data in a new CHD. Only <see cref="Proven"/> allows deleting the source.</summary>
public enum SourceProofState
{
    NotRequested = 0,

    /// <summary>Every byte of the source image files, and the track layout, was read back from the CHD.</summary>
    Proven = 1,

    /// <summary>The CHD was read back and its data or track layout is not the source's.</summary>
    Different = 2,

    /// <summary>This source format cannot be compared.</summary>
    NotComparable = 3,

    /// <summary>The descriptor has details a CHD does not keep, such as ISRC codes, a catalog number or more index points.</summary>
    ExtraDetails = 4,

    /// <summary>The temporary folder has no room for the extracted tracks.</summary>
    NoSpace = 5,

    /// <summary>The comparison could not finish.</summary>
    Failed = 6,

    /// <summary>The source archive has files that were not converted.</summary>
    ArchiveHasOtherFiles = 7
}
