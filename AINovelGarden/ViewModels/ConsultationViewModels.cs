using System.Collections.ObjectModel;
using AINovelGarden.Infrastructure;
using AINovelGarden.Models;
using AINovelGarden.Services;

namespace AINovelGarden.ViewModels;

public sealed class ConsultationFocusOption : ObservableObject
{
    public ConsultationFocusArea Focus { get; }
    private string _displayName;
    public string DisplayName
    {
        get => _displayName;
        set => SetProperty(ref _displayName, value);
    }

    public ConsultationFocusOption(ConsultationFocusArea focus, string displayName)
    {
        Focus = focus;
        _displayName = displayName;
    }
}

public sealed class ConsultationTurnViewModel : ObservableObject
{
    public ConsultationTurn Model { get; }

    public ConsultationTurnViewModel(ConsultationTurn model)
    {
        Model = model;
    }

    public string Id => Model.Id;
    public bool IsAssistant => Model.IsAssistant;
    public string RoleLabel => Model.RoleLabel;
    public string Content => Model.Content;
    public DateTimeOffset CreatedAt => Model.CreatedAt;
    public bool IsCompactedIntoDigest => Model.IsCompactedIntoDigest;
    public IReadOnlyList<string> FollowUpQuestions => Model.FollowUpQuestions;
    public bool HasFollowUpQuestions => Model.FollowUpQuestions.Count > 0;
    public string CompactedBadgeText => LocalizationService.Instance.Get("Consult.Chat.CompactedBadge");

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(RoleLabel));
        OnPropertyChanged(nameof(CompactedBadgeText));
    }

    public void NotifyCompactedChanged()
    {
        OnPropertyChanged(nameof(IsCompactedIntoDigest));
    }
}

public sealed class ConceptProposalViewModel : ObservableObject
{
    public ConceptUpdateProposal Model { get; }
    private bool _isStale;

    public ConceptProposalViewModel(ConceptUpdateProposal model, bool isStale)
    {
        Model = model;
        _isStale = isStale;
    }

    public string ProposalId => Model.ProposalId;
    public ConceptSectionKind Section => Model.Section;
    public ConceptProposalOperation Operation => Model.Operation;
    public string TargetDisplayName => Model.TargetDisplayName;
    public string BeforePreview => Model.BeforePreview;
    public string AfterPreview => Model.AfterPreview;
    public string Reason => Model.Reason;
    public bool TargetsConfirmedItem => Model.TargetsConfirmedItem;
    public bool IsStale
    {
        get => _isStale;
        set
        {
            if (SetProperty(ref _isStale, value))
            {
                OnPropertyChanged(nameof(CanApprove));
                OnPropertyChanged(nameof(ShowBlockedBanner));
                OnPropertyChanged(nameof(BlockedReasonText));
            }
        }
    }

    public bool CanApprove => !TargetsConfirmedItem && !IsStale && Model.Status == ConceptProposalStatus.Pending;
    public bool ShowBlockedBanner => TargetsConfirmedItem || IsStale;

    public string SectionDisplayName => LocalizationService.Instance.Get($"Consult.Section.{Model.Section}");
    public string OperationDisplayName => LocalizationService.Instance.Get($"Consult.Op.{Model.Operation}");
    public string BlockedReasonText => TargetsConfirmedItem
        ? LocalizationService.Instance.Get("Consult.Proposal.LockedBanner")
        : IsStale
            ? LocalizationService.Instance.Get("Consult.Proposal.StaleBanner")
            : string.Empty;

    public void RefreshState(bool isStale)
    {
        _isStale = isStale;
        OnPropertyChanged(nameof(TargetDisplayName));
        OnPropertyChanged(nameof(BeforePreview));
        OnPropertyChanged(nameof(AfterPreview));
        OnPropertyChanged(nameof(TargetsConfirmedItem));
        OnPropertyChanged(nameof(IsStale));
        OnPropertyChanged(nameof(CanApprove));
        OnPropertyChanged(nameof(ShowBlockedBanner));
        OnPropertyChanged(nameof(BlockedReasonText));
        OnPropertyChanged(nameof(SectionDisplayName));
        OnPropertyChanged(nameof(OperationDisplayName));
    }
}

public sealed class ConceptCharacterViewModel : ObservableObject
{
    private readonly Action _onChanged;
    public ConceptCharacterCard Model { get; }

    public ConceptCharacterViewModel(ConceptCharacterCard model, Action onChanged)
    {
        Model = model;
        _onChanged = onChanged;
    }

    public string Id => Model.Id;

    public bool IsConfirmed
    {
        get => Model.IsConfirmed;
        set { if (Model.IsConfirmed != value) { Model.IsConfirmed = value; OnPropertyChanged(); OnPropertyChanged(nameof(LockLabel)); _onChanged(); } }
    }

    public string LockLabel => IsConfirmed
        ? LocalizationService.Instance.Get("Consult.Lock.Confirmed")
        : LocalizationService.Instance.Get("Consult.Lock.Draft");

    public string Name
    {
        get => Model.Name;
        set { if (Model.Name != value) { Model.Name = value; OnPropertyChanged(); OnPropertyChanged(nameof(DisplayName)); _onChanged(); } }
    }

    public string DisplayName => Model.DisplayName;

    public string Reading
    {
        get => Model.Reading;
        set { if (Model.Reading != value) { Model.Reading = value; OnPropertyChanged(); _onChanged(); } }
    }

    public string Role
    {
        get => Model.Role;
        set { if (Model.Role != value) { Model.Role = value; OnPropertyChanged(); _onChanged(); } }
    }

    public string Appearance
    {
        get => Model.Appearance;
        set { if (Model.Appearance != value) { Model.Appearance = value; OnPropertyChanged(); _onChanged(); } }
    }

    public string Personality
    {
        get => Model.Personality;
        set { if (Model.Personality != value) { Model.Personality = value; OnPropertyChanged(); _onChanged(); } }
    }

    public string SpeechStyle
    {
        get => Model.SpeechStyle;
        set { if (Model.SpeechStyle != value) { Model.SpeechStyle = value; OnPropertyChanged(); _onChanged(); } }
    }

    public string Abilities
    {
        get => Model.Abilities;
        set { if (Model.Abilities != value) { Model.Abilities = value; OnPropertyChanged(); _onChanged(); } }
    }

    public string Notes
    {
        get => Model.Notes;
        set { if (Model.Notes != value) { Model.Notes = value; OnPropertyChanged(); _onChanged(); } }
    }

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(LockLabel));
        OnPropertyChanged(nameof(DisplayName));
    }
}

public sealed class ConceptRelationshipViewModel : ObservableObject
{
    private readonly Action _onChanged;
    public ConceptRelationshipCard Model { get; }

    public ConceptRelationshipViewModel(ConceptRelationshipCard model, Action onChanged)
    {
        Model = model;
        _onChanged = onChanged;
    }

    public string Id => Model.Id;

    public bool IsConfirmed
    {
        get => Model.IsConfirmed;
        set { if (Model.IsConfirmed != value) { Model.IsConfirmed = value; OnPropertyChanged(); OnPropertyChanged(nameof(LockLabel)); _onChanged(); } }
    }

    public string LockLabel => IsConfirmed
        ? LocalizationService.Instance.Get("Consult.Lock.Confirmed")
        : LocalizationService.Instance.Get("Consult.Lock.Draft");

    public string FromCharacterName
    {
        get => Model.FromCharacterName;
        set { if (Model.FromCharacterName != value) { Model.FromCharacterName = value; OnPropertyChanged(); _onChanged(); } }
    }

    public string ToCharacterName
    {
        get => Model.ToCharacterName;
        set { if (Model.ToCharacterName != value) { Model.ToCharacterName = value; OnPropertyChanged(); _onChanged(); } }
    }

    public string RelationType
    {
        get => Model.RelationType;
        set { if (Model.RelationType != value) { Model.RelationType = value; OnPropertyChanged(); _onChanged(); } }
    }

    public string Description
    {
        get => Model.Description;
        set { if (Model.Description != value) { Model.Description = value; OnPropertyChanged(); _onChanged(); } }
    }

    public void RefreshLocalization() => OnPropertyChanged(nameof(LockLabel));
}

public sealed class ConceptLoreViewModel : ObservableObject
{
    private readonly Action _onChanged;
    public ConceptLoreCard Model { get; }

    public ConceptLoreViewModel(ConceptLoreCard model, Action onChanged)
    {
        Model = model;
        _onChanged = onChanged;
    }

    public string Id => Model.Id;

    public bool IsConfirmed
    {
        get => Model.IsConfirmed;
        set { if (Model.IsConfirmed != value) { Model.IsConfirmed = value; OnPropertyChanged(); OnPropertyChanged(nameof(LockLabel)); _onChanged(); } }
    }

    public string LockLabel => IsConfirmed
        ? LocalizationService.Instance.Get("Consult.Lock.Confirmed")
        : LocalizationService.Instance.Get("Consult.Lock.Draft");

    public string Name
    {
        get => Model.Name;
        set { if (Model.Name != value) { Model.Name = value; OnPropertyChanged(); _onChanged(); } }
    }

    public LoreCategory Category
    {
        get => Model.Category;
        set { if (Model.Category != value) { Model.Category = value; OnPropertyChanged(); _onChanged(); } }
    }

    public string Summary
    {
        get => Model.Summary;
        set { if (Model.Summary != value) { Model.Summary = value; OnPropertyChanged(); _onChanged(); } }
    }

    public string Details
    {
        get => Model.Details;
        set { if (Model.Details != value) { Model.Details = value; OnPropertyChanged(); _onChanged(); } }
    }

    public void RefreshLocalization() => OnPropertyChanged(nameof(LockLabel));
}

public sealed class ConceptForeshadowingViewModel : ObservableObject
{
    private readonly Action _onChanged;
    public ConceptForeshadowingCard Model { get; }

    public ConceptForeshadowingViewModel(ConceptForeshadowingCard model, Action onChanged)
    {
        Model = model;
        _onChanged = onChanged;
    }

    public string Id => Model.Id;

    public bool IsConfirmed
    {
        get => Model.IsConfirmed;
        set { if (Model.IsConfirmed != value) { Model.IsConfirmed = value; OnPropertyChanged(); OnPropertyChanged(nameof(LockLabel)); _onChanged(); } }
    }

    public string LockLabel => IsConfirmed
        ? LocalizationService.Instance.Get("Consult.Lock.Confirmed")
        : LocalizationService.Instance.Get("Consult.Lock.Draft");

    public string Title
    {
        get => Model.Title;
        set { if (Model.Title != value) { Model.Title = value; OnPropertyChanged(); _onChanged(); } }
    }

    public string Description
    {
        get => Model.Description;
        set { if (Model.Description != value) { Model.Description = value; OnPropertyChanged(); _onChanged(); } }
    }

    public string PlannedPlantPoint
    {
        get => Model.PlannedPlantPoint;
        set { if (Model.PlannedPlantPoint != value) { Model.PlannedPlantPoint = value; OnPropertyChanged(); _onChanged(); } }
    }

    public string PlannedPayoffPoint
    {
        get => Model.PlannedPayoffPoint;
        set { if (Model.PlannedPayoffPoint != value) { Model.PlannedPayoffPoint = value; OnPropertyChanged(); _onChanged(); } }
    }

    public void RefreshLocalization() => OnPropertyChanged(nameof(LockLabel));
}

public sealed class ConceptEpisodeOutlineViewModel : ObservableObject
{
    private readonly Action _onChanged;
    public ConceptEpisodeOutline Model { get; }
    public ConceptChapterPlanViewModel ParentChapter { get; }

    public ConceptEpisodeOutlineViewModel(ConceptChapterPlanViewModel parent, ConceptEpisodeOutline model, Action onChanged)
    {
        ParentChapter = parent;
        Model = model;
        _onChanged = onChanged;
    }

    public string Id => Model.Id;

    public bool IsConfirmed
    {
        get => Model.IsConfirmed;
        set { if (Model.IsConfirmed != value) { Model.IsConfirmed = value; OnPropertyChanged(); OnPropertyChanged(nameof(LockLabel)); _onChanged(); } }
    }

    public string LockLabel => IsConfirmed
        ? LocalizationService.Instance.Get("Consult.Lock.Confirmed")
        : LocalizationService.Instance.Get("Consult.Lock.Draft");

    public string Title
    {
        get => Model.Title;
        set { if (Model.Title != value) { Model.Title = value; OnPropertyChanged(); _onChanged(); } }
    }

    public string OutlineMemo
    {
        get => Model.OutlineMemo;
        set { if (Model.OutlineMemo != value) { Model.OutlineMemo = value; OnPropertyChanged(); _onChanged(); } }
    }

    public int TargetWordCount
    {
        get => Model.TargetWordCount;
        set
        {
            var clamped = Math.Clamp(value, 300, 30000);
            if (Model.TargetWordCount != clamped)
            {
                Model.TargetWordCount = clamped;
                OnPropertyChanged();
                _onChanged();
            }
        }
    }

    public void RefreshLocalization() => OnPropertyChanged(nameof(LockLabel));
}

public sealed class ConceptChapterPlanViewModel : ObservableObject
{
    private readonly Action _onChanged;
    public ConceptChapterPlan Model { get; }
    public ObservableCollection<ConceptEpisodeOutlineViewModel> Episodes { get; } = [];

    public ConceptChapterPlanViewModel(ConceptChapterPlan model, Action onChanged)
    {
        Model = model;
        _onChanged = onChanged;
        foreach (var ep in model.Episodes.OrderBy(e => e.Order))
        {
            Episodes.Add(new ConceptEpisodeOutlineViewModel(this, ep, onChanged));
        }
    }

    public string Id => Model.Id;

    public bool IsConfirmed
    {
        get => Model.IsConfirmed;
        set { if (Model.IsConfirmed != value) { Model.IsConfirmed = value; OnPropertyChanged(); OnPropertyChanged(nameof(LockLabel)); _onChanged(); } }
    }

    public string LockLabel => IsConfirmed
        ? LocalizationService.Instance.Get("Consult.Lock.Confirmed")
        : LocalizationService.Instance.Get("Consult.Lock.Draft");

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

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(LockLabel));
        foreach (var ep in Episodes)
        {
            ep.RefreshLocalization();
        }
    }
}
