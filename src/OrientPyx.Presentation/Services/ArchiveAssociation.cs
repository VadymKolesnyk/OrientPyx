using OrientPyx.DataAccess.Persistence;

namespace OrientPyx.Presentation.Services;

public enum ArchiveAssociationState
{
    /// <summary>A build run from source, or a system without the association.</summary>
    Unavailable,

    /// <summary>A double click on a competition archive opens this copy of the program.</summary>
    ThisProgram,

    /// <summary>It opens something else: another program or another copy of OrientPyx.</summary>
    Other,

    /// <summary>Nothing opens it.</summary>
    None,

    /// <summary>macOS runs a downloaded program from a temporary copy until it is moved; nothing to point at yet.</summary>
    MoveFirst
}

/// <param name="Handler">The program that opens archives now, when known.</param>
public sealed record ArchiveAssociationStatus(ArchiveAssociationState State, string? Handler = null);

/// <summary>Which program opens <c>.opyx</c> files on this computer, and making it this one («Налаштування → Файли .opyx»).</summary>
public interface IArchiveAssociation
{
    Task<ArchiveAssociationStatus> CheckAsync();

    /// <summary>Points <c>.opyx</c> at this copy, then checks what the system really does — the user's own choice may win.</summary>
    Task<ArchiveAssociationStatus> AssociateAsync();
}

/// <inheritdoc cref="IArchiveAssociation"/>
public sealed class ArchiveAssociation : IArchiveAssociation
{
    public Task<ArchiveAssociationStatus> CheckAsync() => Task.Run(Check);

    public Task<ArchiveAssociationStatus> AssociateAsync() => Task.Run(() =>
    {
        var before = Check();
        if (before.State is ArchiveAssociationState.Unavailable or ArchiveAssociationState.MoveFirst)
            return before;
        if (OperatingSystem.IsWindows())
            FileAssociation.Register(Environment.ProcessPath);
        else if (OperatingSystem.IsMacOS())
            MacFileAssociation.Register(AppDatabasePaths.InstallDirectory!);
        return Check();
    });

    private static ArchiveAssociationStatus Check()
    {
        if (AppDatabasePaths.InstallDirectory is not { } install)
            return new(ArchiveAssociationState.Unavailable);
        try
        {
            if (OperatingSystem.IsWindows())
                return Compare(FileAssociation.CurrentHandler(), install);
            if (OperatingSystem.IsMacOS())
                return install.Contains("/AppTranslocation/", StringComparison.Ordinal)
                    ? new(ArchiveAssociationState.MoveFirst)
                    : Compare(MacFileAssociation.CurrentHandler(), install);
        }
        catch (Exception ex)
        {
            Program.ActivityLog?.Error("Check the .opyx association", ex);
        }
        return new(ArchiveAssociationState.Unavailable);
    }

    /// <summary>The handler is this copy when it is the program's folder / bundle or lies in it.</summary>
    internal static ArchiveAssociationStatus Compare(string? handler, string installDirectory) =>
        string.IsNullOrWhiteSpace(handler) ? new(ArchiveAssociationState.None)
        : AppDatabasePaths.IsSameOrInside(handler, installDirectory) ? new(ArchiveAssociationState.ThisProgram, handler)
        : new(ArchiveAssociationState.Other, handler);

    /// <summary>
    /// Whether a launch of this copy points <c>.opyx</c> at itself (Windows): only when nothing opens the archives, the
    /// program that did is gone (a deleted copy, an unplugged flash drive) or it is this copy already (the path refreshed).
    /// Another existing program or copy keeps them until «Відкривати цією програмою»; the install takes them anyway.
    /// </summary>
    internal static bool ClaimsOnLaunch(string? handler, string installDirectory) =>
        Compare(handler, installDirectory).State != ArchiveAssociationState.Other
        || (Path.IsPathFullyQualified(handler!) && !File.Exists(handler));
}
