using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.Localization;

namespace OrientPyx.Presentation;

/// <summary>
/// The first start's question: which folder keeps the competitions. Shown over the loading window, before anything reads
/// that folder. <see cref="ChosenPath"/> stays null when the window is closed without «Продовжити» — the default data
/// folder is used then and the next start asks again. Built in code, like <see cref="StartupWindow"/>.
/// </summary>
internal sealed class EventsFolderWindow : Window
{
    private readonly ILocalizationService _localization;
    private readonly IEventsFolderChoice _choice;
    private readonly TextBlock _error;

    public EventsFolderWindow(ILocalizationService localization, IEventsFolderChoice choice)
    {
        _localization = localization;
        _choice = choice;

        Title = localization.Get("App.Title");
        Width = 600;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        CanResize = false;
        Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://OrientPyx/Assets/orientpyx.ico")));

        FolderBox = new TextBox { Text = choice.Suggested };
        var browse = new Button { Content = localization.Get("EventsFolder.Browse"), Classes = { "ghost" } };
        browse.Click += async (_, _) => await BrowseAsync();
        _error = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false,
            [!TextBlock.ForegroundProperty] = this.GetResourceObservable("DangerBrush").ToBinding(),
        };
        FolderBox.TextChanged += (_, _) => _error.IsVisible = false;

        var confirm = new Button
        {
            Content = localization.Get("EventsFolder.Continue"),
            Classes = { "accent" },
            HorizontalAlignment = HorizontalAlignment.Right,
            IsDefault = true,
        };
        confirm.Click += (_, _) => Confirm();

        DockPanel.SetDock(browse, Dock.Right);
        browse.Margin = new Thickness(8, 0, 0, 0);
        Content = new StackPanel
        {
            Margin = new Thickness(28, 24),
            Spacing = 14,
            Children =
            {
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 14,
                    Children =
                    {
                        new Image
                        {
                            Source = new Bitmap(AssetLoader.Open(new Uri("avares://OrientPyx/Assets/orientpyx.png"))),
                            Width = 40,
                            Height = 40,
                        },
                        new TextBlock
                        {
                            Text = localization.Get("EventsFolder.Title"),
                            FontSize = 20,
                            FontWeight = FontWeight.SemiBold,
                            VerticalAlignment = VerticalAlignment.Center,
                        },
                    },
                },
                new TextBlock { Text = localization.Get("EventsFolder.Text"), TextWrapping = TextWrapping.Wrap },
                new DockPanel { Children = { browse, FolderBox } },
                _error,
                confirm,
            },
        };
    }

    /// <summary>The confirmed folder; null when the window was closed without choosing.</summary>
    public string? ChosenPath { get; private set; }

    internal TextBox FolderBox { get; }

    /// <summary>The message under the field; blank while there is none.</summary>
    internal string ErrorText => _error.IsVisible ? _error.Text ?? string.Empty : string.Empty;

    internal void Confirm()
    {
        if (!Validate())
            return;
        ChosenPath = Path.GetFullPath(FolderBox.Text!.Trim());
        Close();
    }

    private bool Validate()
    {
        var problem = _choice.Check(FolderBox.Text);
        _error.Text = problem == EventsFolderProblem.None ? string.Empty : _localization.Get($"EventsFolder.Problem.{problem}");
        _error.IsVisible = problem != EventsFolderProblem.None;
        return problem == EventsFolderProblem.None;
    }

    private async Task BrowseAsync()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = _localization.Get("EventsFolder.Title"),
            AllowMultiple = false,
        });
        if (folders.Count == 0 || folders[0].TryGetLocalPath() is not { } path)
            return;
        FolderBox.Text = path;
        // After the field's own change notification, which clears the message.
        Avalonia.Threading.Dispatcher.UIThread.Post(() => Validate());
    }
}
