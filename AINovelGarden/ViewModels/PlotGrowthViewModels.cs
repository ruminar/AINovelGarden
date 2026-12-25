using AINovelGarden.Infrastructure;
using AINovelGarden.Models;
using AINovelGarden.Services;

namespace AINovelGarden.ViewModels;

public sealed class PlotExpansionAngleOption : ObservableObject
{
    public PlotExpansionAngle Angle { get; }
    private string _displayName;
    public string DisplayName
    {
        get => _displayName;
        set => SetProperty(ref _displayName, value);
    }

    public PlotExpansionAngleOption(PlotExpansionAngle angle, string displayName)
    {
        Angle = angle;
        _displayName = displayName;
    }
}

public sealed class PlotArcStageOption : ObservableObject
{
    public PlotArcStage Stage { get; }
    private string _displayName;
    public string DisplayName
    {
        get => _displayName;
        set => SetProperty(ref _displayName, value);
    }

    public PlotArcStageOption(PlotArcStage stage, string displayName)
    {
        Stage = stage;
        _displayName = displayName;
    }
}

public sealed class PlotArcBalanceItemViewModel : ObservableObject
{
    public PlotArcStage Stage { get; }
    public double CurrentEpisodes { get; }
    public double IdealEpisodes { get; }
    public int BeatCount { get; }
    public bool IsUnderweight { get; }

    public PlotArcBalanceItemViewModel(PlotArcStageBalance balance)
    {
        Stage = balance.Stage;
        CurrentEpisodes = balance.CurrentEpisodes;
        IdealEpisodes = balance.IdealEpisodes;
        BeatCount = balance.BeatCount;
        IsUnderweight = balance.IsUnderweight;
    }

    public string DisplayText
    {
        get
        {
            var label = LocalizationService.Instance.Get($"PlotGrowth.Arc.{Stage}");
            var warn = IsUnderweight ? " ⚠" : string.Empty;
            return $"{label}: {CurrentEpisodes:0.0}/{IdealEpisodes:0.0}{warn}";
        }
    }
}

public sealed class PlotBeatViewModel : ObservableObject
{
    private readonly Action _onChanged;
    public PlotBeat Model { get; }

    public PlotBeatViewModel(PlotBeat model, Action onChanged)
    {
        Model = model;
        _onChanged = onChanged;
    }

    public string Id => Model.Id;
    public bool IsCoreSeed => Model.IsCoreSeed;
    public bool CanDelete => !Model.IsCoreSeed;

    public int DisplayOrderNumber => Model.Order + 1;

    public bool IsConfirmed
    {
        get => Model.IsConfirmed;
        set { if (Model.IsConfirmed != value) { Model.IsConfirmed = value; OnPropertyChanged(); OnPropertyChanged(nameof(LockLabel)); _onChanged(); } }
    }

    public string LockLabel => IsConfirmed
        ? LocalizationService.Instance.Get("Consult.Lock.Confirmed")
        : LocalizationService.Instance.Get("Consult.Lock.Draft");

    public string CoreBadgeText => LocalizationService.Instance.Get("PlotGrowth.Beat.CoreBadge");

    public PlotArcStage ArcStage
    {
        get => Model.ArcStage;
        set { if (Model.ArcStage != value) { Model.ArcStage = value; OnPropertyChanged(); _onChanged(); } }
    }

    public PlotExpansionAngle Angle
    {
        get => Model.Angle;
        set { if (Model.Angle != value) { Model.Angle = value; OnPropertyChanged(); _onChanged(); } }
    }

    public double EstimatedEpisodes
    {
        get => Model.EstimatedEpisodes;
        set
        {
            var clamped = Math.Clamp(Math.Round(value * 2.0) / 2.0, 0.5, 5.0);
            if (Math.Abs(Model.EstimatedEpisodes - clamped) > 0.001)
            {
                Model.EstimatedEpisodes = clamped;
                OnPropertyChanged();
                _onChanged();
            }
        }
    }

    public string Title
    {
        get => Model.Title;
        set { if (Model.Title != value) { Model.Title = value; OnPropertyChanged(); _onChanged(); } }
    }

    public string Summary
    {
        get => Model.Summary;
        set { if (Model.Summary != value) { Model.Summary = value; OnPropertyChanged(); _onChanged(); } }
    }

    public string StoryValue
    {
        get => Model.StoryValue;
        set { if (Model.StoryValue != value) { Model.StoryValue = value; OnPropertyChanged(); _onChanged(); } }
    }

    public string InvolvedCharactersText
    {
        get => string.Join(", ", Model.InvolvedCharacters);
        set
        {
            var list = (value ?? string.Empty)
                .Split([',', '、', '，'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            Model.InvolvedCharacters = list;
            OnPropertyChanged();
            _onChanged();
        }
    }

    public void NotifyOrderChanged() => OnPropertyChanged(nameof(DisplayOrderNumber));

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(LockLabel));
        OnPropertyChanged(nameof(CoreBadgeText));
    }
}

public sealed class PlotBeatProposalViewModel : ObservableObject
{
    public PlotBeatProposal Model { get; }

    public PlotBeatProposalViewModel(PlotBeatProposal model)
    {
        Model = model;
    }

    public string ProposalId => Model.ProposalId;
    public string Title => Model.Title;
    public string Summary => Model.Summary;
    public string StoryValue => Model.StoryValue;
    public double EstimatedEpisodes => Model.EstimatedEpisodes;
    public string AngleDisplayName => LocalizationService.Instance.Get($"PlotGrowth.Angle.{Model.Angle}");
    public string ArcStageDisplayName => LocalizationService.Instance.Get($"PlotGrowth.Arc.{Model.ArcStage}");
    public string EpisodesBadgeText => LocalizationService.Instance.Format("PlotGrowth.Proposal.EpisodesBadge", Model.EstimatedEpisodes);
    public string InvolvedCharactersDisplay => Model.InvolvedCharacters.Count > 0
        ? string.Join(", ", Model.InvolvedCharacters)
        : string.Empty;
    public bool HasInvolvedCharacters => Model.InvolvedCharacters.Count > 0;

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(AngleDisplayName));
        OnPropertyChanged(nameof(ArcStageDisplayName));
        OnPropertyChanged(nameof(EpisodesBadgeText));
    }
}

public sealed class PlotCharacterProposalViewModel : ObservableObject
{
    public PlotCharacterProposal Model { get; }

    public PlotCharacterProposalViewModel(PlotCharacterProposal model)
    {
        Model = model;
    }

    public string ProposalId => Model.ProposalId;
    public string Name => Model.Name;
    public string Role => Model.Role;
    public string Appearance => Model.Appearance;
    public string Personality => Model.Personality;
    public string SpeechStyle => Model.SpeechStyle;
    public string StoryImpact => Model.StoryImpact;
    public string HeaderText => string.IsNullOrWhiteSpace(Role) ? Name : $"{Name} [{Role}]";
}

public sealed class PlotGrowthCharacterViewModel : ObservableObject
{
    public PlotGrowthCharacter Model { get; }

    public PlotGrowthCharacterViewModel(PlotGrowthCharacter model)
    {
        Model = model;
    }

    public string Id => Model.Id;
    public string Name => Model.Name;
    public string Role => Model.Role;
    public string StoryImpact => Model.StoryImpact;
    public bool IsSyncedToConsultation => !string.IsNullOrWhiteSpace(Model.LinkedConceptCharacterId);
    public string SyncBadgeText => IsSyncedToConsultation
        ? LocalizationService.Instance.Get("PlotGrowth.Char.SyncedBadge")
        : LocalizationService.Instance.Get("PlotGrowth.Char.UnsyncedBadge");
    public string DisplaySummary => string.IsNullOrWhiteSpace(Role) ? Name : $"{Name} ({Role})";

    public void RefreshState()
    {
        OnPropertyChanged(nameof(IsSyncedToConsultation));
        OnPropertyChanged(nameof(SyncBadgeText));
    }
}
