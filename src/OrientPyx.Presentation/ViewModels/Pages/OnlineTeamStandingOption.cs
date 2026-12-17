using CommunityToolkit.Mvvm.ComponentModel;
using OrientPyx.Presentation.Services;

namespace OrientPyx.Presentation.ViewModels.Pages;

/// <summary>A team standing on «Онлайн-результати» with its «Публікувати онлайн» — the same setting as the tick on
/// «Загальнокомандний залік»; a change is written to the standing at once.</summary>
public sealed partial class OnlineTeamStandingOption : ObservableObject
{
    private readonly Func<Guid, bool, Task> _save;
    private readonly bool _ready;

    public OnlineTeamStandingOption(Guid id, string name, bool publish, Func<Guid, bool, Task> save)
    {
        Id = id;
        Name = name;
        _save = save;
        Publish = publish;
        _ready = true;
    }

    public Guid Id { get; }

    public string Name { get; }

    [ObservableProperty]
    private bool _publish;

    partial void OnPublishChanged(bool value)
    {
        if (_ready)
            _save(Id, value).Forget();
    }
}
