using CommunityToolkit.Mvvm.ComponentModel;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Localization;

namespace OrientPyx.Presentation.ViewModels.Pages;

/// <summary>One backup file of the open competition in the list of «Резервні копії».</summary>
public sealed class BackupRowViewModel : ObservableObject
{
    public BackupRowViewModel(BackupFileInfo file, ILocalizationService localization)
    {
        File = file;
        TimeText = $"{file.Time:dd.MM.yyyy HH:mm:ss}";
        KindText = file.Kind switch
        {
            BackupKind.DayClosed => string.Format(localization.Get("Backups.Kind.DayClosed"), file.DayNumber),
            BackupKind.Exit => localization.Get("Backups.Kind.Exit"),
            BackupKind.Manual => localization.Get("Backups.Kind.Manual"),
            BackupKind.BeforeClear => localization.Get("Backups.Kind.BeforeClear"),
            _ => localization.Get("Backups.Kind.Regular"),
        };
        SizeText = file.Bytes >= 1024 * 1024
            ? string.Format(localization.Get("Backups.Size.Mb"), $"{file.Bytes / 1048576.0:0.0}")
            : string.Format(localization.Get("Backups.Size.Kb"), Math.Max(1, (file.Bytes + 1023) / 1024));
    }

    public BackupFileInfo File { get; }

    public DateTime Time => File.Time;

    public long Bytes => File.Bytes;

    public string TimeText { get; }

    public string KindText { get; }

    public string SizeText { get; }
}
