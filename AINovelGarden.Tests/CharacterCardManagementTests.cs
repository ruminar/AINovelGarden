using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using AINovelGarden.Models;
using AINovelGarden.Services;
using AINovelGarden.ViewModels;
using Xunit;

namespace AINovelGarden.Tests;

public sealed class CharacterCardManagementTests : IDisposable
{
    private readonly string _root;

    public CharacterCardManagementTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "AINovelGarden_CharCardTests_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_root);
        LocalizationService.Instance.ApplyLanguage("ja");
    }

    public void Dispose()
    {
        LocalizationService.Instance.ApplyLanguage(LocalizationService.SystemSettingValue);
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch
        {
            // Ignore cleanup errors
        }
    }

    [Fact]
    public void DuplicateCharacter_CopiesAllFieldsAndRefs_NoNameSuffix_StartsDisabled_SelectedAndIndependent()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);

        var ch = new NovelChapter { Order = 0, ChapterNumber = 1, Title = "第一章" };
        var novel = new NovelProject { Title = "複製テスト作品", Chapters = [ch] };
        repo.SaveNovel(novel, []);

        var refAsset = new ReferenceAsset
        {
            Id = "asset-alice-1",
            Name = "アリス立ち絵",
            Category = ReferenceAssetCategory.CharacterSheet,
            NovelId = novel.Id
        };
        repo.SaveReferenceAssets([refAsset]);

        var original = new CharacterProfile
        {
            Name = "アリス",
            ManagementLabel = "入学当初",
            IsEnabled = true,
            Reading = "ありす",
            Role = "主人公・見習い魔導士",
            Appearance = "紺色の制服と銀髪ショート",
            Personality = "まっすぐで好奇心旺盛",
            SpeechStyle = "一人称『私』、丁寧語",
            Abilities = "初級風魔法",
            CurrentStatusAndChanges = "学園に入学したばかり",
            ReferenceAssetIds = [refAsset.Id]
        };
        novel.Bible.Characters.Add(original);
        repo.SaveNovel(novel, []);
        repo.SaveEpisode(novel, new NovelEpisode { NovelId = novel.Id, ChapterId = ch.Id, EpisodeNumber = 1, Title = "第1話", BodyText = "本文" });

        var vm = new MainViewModel(paths);
        vm.ActiveTab = "Bible";

        var srcVm = Assert.Single(vm.BibleCharacters);
        Assert.True(srcVm.IsEnabled);
        Assert.False(vm.EnableCharacterCommand.CanExecute(srcVm));
        Assert.True(vm.DisableCharacterCommand.CanExecute(srcVm));

        // Duplicate via command
        vm.DuplicateCharacterCommand.Execute(srcVm);

        Assert.Equal(2, vm.BibleCharacters.Count);
        var dupVm = vm.BibleCharacters[1];
        Assert.Same(dupVm, vm.SelectedCharacter);

        // Exact copy with NO "(コピー)" suffix, independent ID, disabled initially
        Assert.NotEqual(srcVm.Id, dupVm.Id);
        Assert.Equal("アリス", dupVm.Name);
        Assert.DoesNotContain("コピー", dupVm.Name);
        Assert.Equal("入学当初", dupVm.ManagementLabel);
        Assert.Equal("ありす", dupVm.Reading);
        Assert.Equal("主人公・見習い魔導士", dupVm.Role);
        Assert.Equal("紺色の制服と銀髪ショート", dupVm.Appearance);
        Assert.Equal("まっすぐで好奇心旺盛", dupVm.Personality);
        Assert.Equal("一人称『私』、丁寧語", dupVm.SpeechStyle);
        Assert.Equal("初級風魔法", dupVm.Abilities);
        Assert.Equal("学園に入学したばかり", dupVm.CurrentStatusAndChanges);
        Assert.Equal([refAsset.Id], dupVm.Model.ReferenceAssetIds);
        Assert.False(dupVm.IsEnabled);
        Assert.True(dupVm.IsDisabled);
        Assert.True(dupVm.CardOpacity < 1.0);
        Assert.True(vm.EnableCharacterCommand.CanExecute(dupVm));
        Assert.False(vm.DisableCharacterCommand.CanExecute(dupVm));

        // Editing the duplicate & changing its refs must NEVER affect the original
        dupVm.ManagementLabel = "修行後";
        dupVm.Appearance = "白い旅装束と長い銀髪";
        dupVm.Abilities = "上級風魔法・蒼嵐";
        dupVm.Model.ReferenceAssetIds.Clear();
        dupVm.RefreshAssetCount();
        vm.SaveNovelCommand.Execute(null);

        Assert.Equal("入学当初", srcVm.ManagementLabel);
        Assert.Equal("紺色の制服と銀髪ショート", srcVm.Appearance);
        Assert.Equal([refAsset.Id], srcVm.Model.ReferenceAssetIds);

        // Deleting the duplicate must NEVER affect the original or the shared reference asset
        vm.DeleteCharacterCommand.Execute(dupVm);
        Assert.Single(vm.BibleCharacters);
        Assert.Equal(srcVm.Id, vm.BibleCharacters[0].Id);
        Assert.Equal([refAsset.Id], vm.BibleCharacters[0].Model.ReferenceAssetIds);
        Assert.Single(vm.ReferenceAssets);
    }

    [Fact]
    public void EnableDisableAndSameNameCards_PersistAcrossRestart_NeverAutoDisableOrMerge_AndLegacyDefaultsEnabled()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);

        var ch = new NovelChapter { Order = 0, ChapterNumber = 1, Title = "第一章" };
        var novel = new NovelProject { Title = "同名カード試験", Chapters = [ch] };
        repo.SaveNovel(novel, []);

        // Write legacy novel.json character without isEnabled / managementLabel
        var novelJsonPath = Path.Combine(paths.GetNovelDirectory(novel.FolderName), "novel.json");
        var legacyChar = new CharacterProfile { Name = "アリス", Role = "初期" };
        novel.Bible.Characters.Add(legacyChar);
        repo.SaveNovel(novel, []);
        var jsonText = File.ReadAllText(novelJsonPath, Encoding.UTF8)
            .Replace("\"IsEnabled\": true,", "")
            .Replace("\"ManagementLabel\": \"\",", "");
        File.WriteAllText(novelJsonPath, jsonText, new UTF8Encoding(false));

        var vm = new MainViewModel(paths);
        vm.ActiveTab = "Bible";

        // Legacy character defaults to enabled
        var card1 = Assert.Single(vm.BibleCharacters);
        Assert.True(card1.IsEnabled);
        Assert.Equal(string.Empty, card1.ManagementLabel);

        card1.ManagementLabel = "入学当初";

        // Duplicate -> card2 (disabled), edit management label to "終盤", then enable card2
        var card2 = vm.DuplicateCharacter(card1)!;
        card2.ManagementLabel = "終盤";
        card2.Appearance = "蒼いマントと王冠";
        Assert.True(vm.SetCharacterEnabled(card2, true));

        // BOTH same-name cards are simultaneously enabled (no auto-disable, no auto-merge!)
        Assert.Equal(2, vm.BibleCharacters.Count);
        Assert.True(card1.IsEnabled);
        Assert.True(card2.IsEnabled);
        Assert.Equal("アリス", card1.DisplayName);
        Assert.Equal("アリス", card2.DisplayName);
        Assert.Equal("アリス [入学当初]", card1.ScopeDisplayName);
        Assert.Equal("アリス [終盤]", card2.ScopeDisplayName);

        // Disable card1 while keeping card2 enabled; disabled card stays selectable & editable
        Assert.True(vm.SetCharacterEnabled(card1, false));
        Assert.False(card1.IsEnabled);
        Assert.True(card2.IsEnabled);
        vm.SelectedCharacter = card1;
        card1.Role = "一年生（過去メモ）";
        vm.SaveNovelCommand.Execute(null);

        // Reload in fresh MainViewModel -> enabled/disabled states & management labels persist
        var vmReloaded = new MainViewModel(paths);
        vmReloaded.ActiveTab = "Bible";
        Assert.Equal(2, vmReloaded.BibleCharacters.Count);
        Assert.False(vmReloaded.BibleCharacters[0].IsEnabled);
        Assert.Equal("入学当初", vmReloaded.BibleCharacters[0].ManagementLabel);
        Assert.Equal("一年生（過去メモ）", vmReloaded.BibleCharacters[0].Role);
        Assert.True(vmReloaded.BibleCharacters[1].IsEnabled);
        Assert.Equal("終盤", vmReloaded.BibleCharacters[1].ManagementLabel);
        Assert.Equal("蒼いマントと王冠", vmReloaded.BibleCharacters[1].Appearance);
    }

    [Fact]
    public async Task AiPromptsAndReferenceSelection_IncludeAllEnabledSameNameCards_ExcludeDisabledCards_ForBothCliAndOllama()
    {
        var novel = new NovelProject
        {
            Title = "蒼嵐のクロニクル",
            Bible = new StoryBible { WorldSetting = "魔法学園都市" }
        };
        var ch = new NovelChapter { Order = 0, ChapterNumber = 1, Title = "第一章" };
        novel.Chapters.Add(ch);

        var disabledCard = new CharacterProfile
        {
            Id = "char-old",
            Name = "アリス",
            ManagementLabel = "入学当初",
            IsEnabled = false,
            Role = "見習い",
            Appearance = "DISABLED_UNIFORM_ONLY",
            Abilities = "DISABLED_WIND_SPARK",
            ReferenceAssetIds = ["asset-disabled-only", "asset-shared"]
        };
        var enabledCardA = new CharacterProfile
        {
            Id = "char-arc",
            Name = "アリス",
            ManagementLabel = "魔法大会編",
            IsEnabled = true,
            Role = "代表選手",
            Appearance = "ENABLED_TOURNAMENT_ROBE",
            Abilities = "ENABLED_GALE_SLASH",
            ReferenceAssetIds = ["asset-enabled-a", "asset-shared"]
        };
        var enabledCardB = new CharacterProfile
        {
            Id = "char-extra",
            Name = "アリス",
            ManagementLabel = "精霊憑依モード",
            IsEnabled = true,
            Role = "精霊契約状態",
            Appearance = "ENABLED_SPIRIT_AURA",
            Abilities = "ENABLED_TEMPEST_NOVA",
            ReferenceAssetIds = ["asset-enabled-b"]
        };
        novel.Bible.Characters.AddRange([disabledCard, enabledCardA, enabledCardB]);

        var ep = new NovelEpisode
        {
            Id = "ep1",
            NovelId = novel.Id,
            ChapterId = ch.Id,
            EpisodeNumber = 1,
            Title = "決勝戦",
            OutlineMemo = "アリスが戦う",
            BodyText = "アリスは蒼い風を纏って舞台に立った。"
        };

        // 1. StoryBibleService.BuildPromptContext -> includes BOTH enabled same-name cards, excludes disabled card, never pollutes Name with ManagementLabel
        var ctx = StoryBibleService.BuildPromptContext(novel);
        Assert.DoesNotContain("DISABLED_UNIFORM_ONLY", ctx);
        Assert.DoesNotContain("DISABLED_WIND_SPARK", ctx);
        Assert.Contains("ENABLED_TOURNAMENT_ROBE", ctx);
        Assert.Contains("ENABLED_GALE_SLASH", ctx);
        Assert.Contains("ENABLED_SPIRIT_AURA", ctx);
        Assert.Contains("ENABLED_TEMPEST_NOVA", ctx);
        Assert.DoesNotContain("魔法大会編", ctx);
        Assert.DoesNotContain("精霊憑依モード", ctx);

        // 2. All prompt builders (shared by Antigravity CLI & Ollama) respect the exact same filter
        var draftPrompt = NovelAiService.BuildDraftPrompt(new EpisodeDraftRequest { Novel = novel, Chapter = ch, EpisodeNumber = 1, OutlineMemo = "決戦" });
        var continuePrompt = NovelAiService.BuildContinuePrompt(new EpisodeContinueRequest { Novel = novel, Episode = ep });
        var revisePrompt = NovelAiService.BuildRevisionPrompt(new EpisodeRevisionRequest { Novel = novel, Episode = ep, RevisionInstruction = "迫力を増す" });
        var consultPrompt = NovelAiService.BuildConsultationPrompt(new ConsultationRequest { Novel = novel, CurrentEpisode = ep, UserMessage = "展開相談" });
        var analyzePrompt = NovelAiService.BuildAnalysisPrompt(novel, ep);
        var consistencyPrompt = NovelAiService.BuildConsistencyCheckPrompt(novel, [ep]);

        var allAssets = new List<ReferenceAsset>
        {
            new() { Id = "asset-disabled-only", Name = "旧制服シート", NovelId = novel.Id, CharacterId = disabledCard.Id },
            new() { Id = "asset-shared", Name = "アリス共通顔シート", NovelId = novel.Id, CharacterId = disabledCard.Id },
            new() { Id = "asset-enabled-a", Name = "大会衣装シート", NovelId = novel.Id, CharacterId = enabledCardA.Id },
            new() { Id = "asset-enabled-b", Name = "精霊憑依シート", NovelId = novel.Id, CharacterId = enabledCardB.Id },
            new() { Id = "asset-bg", Name = "闘技場背景", NovelId = novel.Id, Category = ReferenceAssetCategory.Background }
        };
        var aiAssets = StoryBibleService.GetAiEligibleReferenceAssets(novel, allAssets);
        Assert.DoesNotContain(aiAssets, a => a.Id == "asset-disabled-only");
        Assert.Contains(aiAssets, a => a.Id == "asset-shared");
        Assert.Contains(aiAssets, a => a.Id == "asset-enabled-a");
        Assert.Contains(aiAssets, a => a.Id == "asset-enabled-b");
        Assert.Contains(aiAssets, a => a.Id == "asset-bg");

        var proposalPrompt = NovelAiService.BuildIllustrationProposalPrompt(novel, ep, aiAssets);

        foreach (var p in new[] { draftPrompt, continuePrompt, revisePrompt, consultPrompt, analyzePrompt, consistencyPrompt, proposalPrompt })
        {
            Assert.DoesNotContain("DISABLED_UNIFORM_ONLY", p);
            Assert.Contains("ENABLED_TOURNAMENT_ROBE", p);
            Assert.Contains("ENABLED_SPIRIT_AURA", p);
        }
        Assert.DoesNotContain("旧制服シート", proposalPrompt);
        Assert.Contains("アリス共通顔シート", proposalPrompt);
        Assert.Contains("大会衣装シート", proposalPrompt);
        Assert.Contains("闘技場背景", proposalPrompt);

        // 3. Verify Ollama execution receives the exact filtered prompt
        string? capturedOllamaBody = null;
        using var http = new HttpClient(new StubHandler(async (req, ct) =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/show")
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"model_info":{"qwen2.context_length":32768}}""", Encoding.UTF8, "application/json") };
            capturedOllamaBody = await req.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"model":"qwen2.5:14b","message":{"role":"assistant","content":"{\"reply\":\"ok\",\"suggestedOutlineSnippet\":\"\"}"},"done":true,"done_reason":"stop"}""" + "\n", Encoding.UTF8, "application/x-ndjson")
            };
        }));
        var paths = new PortablePathService(_root);
        var ai = new NovelAiService(new AntigravityCliRunner(paths), new DpapiSecretStore(paths.SecretsFilePath), ollamaClient: new OllamaClient(http));
        var ollamaSettings = new AppSettings { TextAiProvider = TextAiProviderKind.Ollama, OllamaModel = "qwen2.5:14b" };

        await ai.ConsultStoryAsync(new ConsultationRequest { Novel = novel, CurrentEpisode = ep, UserMessage = "相談" }, ollamaSettings);
        Assert.NotNull(capturedOllamaBody);
        Assert.DoesNotContain("DISABLED_UNIFORM_ONLY", capturedOllamaBody);
        Assert.Contains("ENABLED_TOURNAMENT_ROBE", capturedOllamaBody);
        Assert.Contains("ENABLED_SPIRIT_AURA", capturedOllamaBody);

        // 4. AdoptCandidate prefers enabled card over disabled historical card
        StoryBibleService.AdoptCandidate(novel.Bible, new SettingCandidate
        {
            Kind = SettingCandidateKind.Character,
            Name = "アリス",
            ExtraField4 = "新奥義・星風"
        });
        Assert.DoesNotContain("新奥義・星風", disabledCard.Abilities);
        Assert.Contains("新奥義・星風", enabledCardA.Abilities);
    }

    [Fact]
    public void DeleteCharacter_RightClickedNonSelectedCard_PreservesSelectedCard()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);

        var ch = new NovelChapter { Order = 0, ChapterNumber = 1, Title = "第一章" };
        var novel = new NovelProject
        {
            Title = "削除対象テスト",
            Chapters = [ch],
            Bible = new StoryBible
            {
                Characters =
                [
                    new CharacterProfile { Name = "主人公" },
                    new CharacterProfile { Name = "サブキャラ" }
                ]
            }
        };
        repo.SaveNovel(novel, []);
        repo.SaveEpisode(novel, new NovelEpisode { NovelId = novel.Id, ChapterId = ch.Id, EpisodeNumber = 1, Title = "第1話", BodyText = "本文" });

        var vm = new MainViewModel(paths);
        vm.ActiveTab = "Bible";
        var hero = vm.BibleCharacters[0];
        var sub = vm.BibleCharacters[1];
        vm.SelectedCharacter = hero;

        // Delete non-selected card (simulating right-click on sub card) -> hero remains selected
        vm.DeleteCharacter(sub);
        Assert.Single(vm.BibleCharacters);
        Assert.Same(hero, vm.SelectedCharacter);
    }

    [Fact]
    public async Task LoreCards_DuplicateEnableDisableSameNamePersistenceAndAiFiltering_WorkIdenticallyForCliAndOllama()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);

        var ch = new NovelChapter { Order = 0, ChapterNumber = 1, Title = "第一章" };
        var novel = new NovelProject
        {
            Title = "固有設定カード試験",
            Chapters = [ch],
            Bible = new StoryBible
            {
                LoreEntries =
                [
                    new LoreEntry
                    {
                        Name = "白銀塔",
                        ManagementLabel = "崩壊前",
                        IsEnabled = true,
                        Category = LoreCategory.Facility,
                        Summary = "LORE_BEFORE_COLLAPSE_SUMMARY",
                        Details = "LORE_BEFORE_COLLAPSE_DETAILS"
                    }
                ]
            }
        };
        repo.SaveNovel(novel, []);
        var ep = new NovelEpisode { NovelId = novel.Id, ChapterId = ch.Id, EpisodeNumber = 1, Title = "第1話", BodyText = "白銀塔を見上げた。" };
        repo.SaveEpisode(novel, ep);

        // Simulate legacy JSON without IsEnabled / ManagementLabel on first entry? We also verify explicit persistence below.
        var vm = new MainViewModel(paths);
        vm.ActiveTab = "Bible";
        vm.ActiveBibleTab = "Lore";

        var lore1 = Assert.Single(vm.BibleLoreEntries);
        Assert.True(lore1.IsEnabled);
        Assert.False(vm.EnableLoreEntryCommand.CanExecute(lore1));
        Assert.True(vm.DisableLoreEntryCommand.CanExecute(lore1));

        // 1. Duplicate -> exact name without suffix, starts disabled, selected immediately
        vm.DuplicateLoreEntryCommand.Execute(lore1);
        Assert.Equal(2, vm.BibleLoreEntries.Count);
        var lore2 = vm.BibleLoreEntries[1];
        Assert.Same(lore2, vm.SelectedLore);
        Assert.NotEqual(lore1.Id, lore2.Id);
        Assert.Equal("白銀塔", lore2.Name);
        Assert.DoesNotContain("コピー", lore2.Name);
        Assert.Equal("崩壊前", lore2.ManagementLabel);
        Assert.Equal(LoreCategory.Facility, lore2.Category);
        Assert.Equal("LORE_BEFORE_COLLAPSE_SUMMARY", lore2.Summary);
        Assert.Equal("LORE_BEFORE_COLLAPSE_DETAILS", lore2.Details);
        Assert.False(lore2.IsEnabled);
        Assert.True(lore2.IsDisabled);
        Assert.True(lore2.CardOpacity < 1.0);
        Assert.True(vm.EnableLoreEntryCommand.CanExecute(lore2));
        Assert.False(vm.DisableLoreEntryCommand.CanExecute(lore2));

        // Edit duplicate independently -> original untouched
        lore2.ManagementLabel = "再建後";
        lore2.Summary = "LORE_REBUILT_SUMMARY";
        lore2.Details = "LORE_REBUILT_DETAILS";
        Assert.Equal("崩壊前", lore1.ManagementLabel);
        Assert.Equal("LORE_BEFORE_COLLAPSE_SUMMARY", lore1.Summary);

        // Duplicate lore2 into lore3 (also same name) and enable BOTH lore2 & lore3 while disabling lore1
        var lore3 = vm.DuplicateLoreEntry(lore2)!;
        lore3.ManagementLabel = "地下遺構";
        lore3.Summary = "LORE_UNDERGROUND_SUMMARY";
        lore3.Details = "LORE_UNDERGROUND_DETAILS";

        Assert.True(vm.SetLoreEntryEnabled(lore2, true));
        Assert.True(vm.SetLoreEntryEnabled(lore3, true));
        Assert.True(vm.SetLoreEntryEnabled(lore1, false));

        // Both lore2 and lore3 remain enabled simultaneously (no auto-disable/merge)
        Assert.False(lore1.IsEnabled);
        Assert.True(lore2.IsEnabled);
        Assert.True(lore3.IsEnabled);

        // 2. Reload in fresh MainViewModel -> states & management labels persist
        var vmReloaded = new MainViewModel(paths);
        vmReloaded.ActiveTab = "Bible";
        Assert.Equal(3, vmReloaded.BibleLoreEntries.Count);
        Assert.False(vmReloaded.BibleLoreEntries[0].IsEnabled);
        Assert.Equal("崩壊前", vmReloaded.BibleLoreEntries[0].ManagementLabel);
        Assert.True(vmReloaded.BibleLoreEntries[1].IsEnabled);
        Assert.Equal("再建後", vmReloaded.BibleLoreEntries[1].ManagementLabel);
        Assert.True(vmReloaded.BibleLoreEntries[2].IsEnabled);
        Assert.Equal("地下遺構", vmReloaded.BibleLoreEntries[2].ManagementLabel);

        // 3. AI prompt filtering (shared by Antigravity CLI & Ollama): includes lore2 & lore3, excludes lore1, never leaks ManagementLabel
        var loadedNovel = vmReloaded.SelectedNovel!.Model;
        var ctx = StoryBibleService.BuildPromptContext(loadedNovel);
        Assert.DoesNotContain("LORE_BEFORE_COLLAPSE_SUMMARY", ctx);
        Assert.Contains("LORE_REBUILT_SUMMARY", ctx);
        Assert.Contains("LORE_UNDERGROUND_SUMMARY", ctx);
        Assert.DoesNotContain("再建後", ctx);
        Assert.DoesNotContain("地下遺構", ctx);

        string? capturedOllamaBody = null;
        using var http = new HttpClient(new StubHandler(async (req, ct) =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/show")
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"model_info":{"qwen2.context_length":32768}}""", Encoding.UTF8, "application/json") };
            capturedOllamaBody = await req.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"model":"qwen2.5:14b","message":{"role":"assistant","content":"{\"reply\":\"ok\",\"suggestedOutlineSnippet\":\"\"}"},"done":true,"done_reason":"stop"}""" + "\n", Encoding.UTF8, "application/x-ndjson")
            };
        }));
        var ai = new NovelAiService(new AntigravityCliRunner(paths), new DpapiSecretStore(paths.SecretsFilePath), ollamaClient: new OllamaClient(http));
        var ollamaSettings = new AppSettings { TextAiProvider = TextAiProviderKind.Ollama, OllamaModel = "qwen2.5:14b" };
        await ai.ConsultStoryAsync(new ConsultationRequest { Novel = loadedNovel, CurrentEpisode = ep, UserMessage = "相談" }, ollamaSettings);
        Assert.NotNull(capturedOllamaBody);
        Assert.DoesNotContain("LORE_BEFORE_COLLAPSE_SUMMARY", capturedOllamaBody);
        Assert.Contains("LORE_REBUILT_SUMMARY", capturedOllamaBody);
        Assert.Contains("LORE_UNDERGROUND_SUMMARY", capturedOllamaBody);

        // 4. AdoptCandidate prefers enabled lore entry over disabled historical entry
        StoryBibleService.AdoptCandidate(loadedNovel.Bible, new SettingCandidate
        {
            Kind = SettingCandidateKind.Lore,
            Name = "白銀塔",
            Details = "最上階に星時計がある"
        });
        Assert.DoesNotContain("最上階に星時計がある", loadedNovel.Bible.LoreEntries[0].Details);
        Assert.Contains("最上階に星時計がある", loadedNovel.Bible.LoreEntries[1].Details);

        // 5. Deleting a non-selected lore card preserves SelectedLore
        vmReloaded.SelectedLore = vmReloaded.BibleLoreEntries[1];
        vmReloaded.DeleteLoreEntry(vmReloaded.BibleLoreEntries[0]);
        Assert.Equal(2, vmReloaded.BibleLoreEntries.Count);
        Assert.Equal("再建後", vmReloaded.SelectedLore!.ManagementLabel);
    }

    [Fact]
    public void RelationshipCard_LegacyJsonWithoutIsEnabled_DefaultsToEnabled()
    {
        const string legacyJson = """
        {
          "Id": "rel-legacy01",
          "FromCharacterName": "アリス",
          "ToCharacterName": "レオン",
          "RelationType": "幼馴染",
          "Description": "昔からの友人"
        }
        """;

        var rel = JsonSerializer.Deserialize<CharacterRelationship>(legacyJson);
        Assert.NotNull(rel);
        Assert.True(rel!.IsEnabled);
        Assert.Equal("アリス", rel.FromCharacterName);
        Assert.Equal("レオン", rel.ToCharacterName);
    }

    [Fact]
    public async Task RelationshipCard_DuplicateCheckBoxMenuSyncPersistenceAiFilterAndDelete()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);
        var novel = new NovelProject { Title = "人物関係カードテスト" };
        novel.Bible.Relationships.Add(new CharacterRelationship
        {
            FromCharacterName = "アリス",
            ToCharacterName = "レオン",
            RelationType = "敵対",
            Description = "REL_EARLY_HOSTILE_DESC"
        });
        var ep = new NovelEpisode { NovelId = novel.Id, EpisodeNumber = 1, Title = "第一話", BodyText = "本文" };
        repo.SaveNovel(novel, [ep]);
        repo.SaveEpisode(novel, ep);

        var vm = new MainViewModel(paths);
        vm.ActiveTab = "Bible";
        vm.ActiveBibleTab = "Relationships";

        var rel1 = Assert.Single(vm.BibleRelationships);
        Assert.True(rel1.IsEnabled);
        Assert.Equal(1.0, rel1.CardOpacity);
        Assert.False(vm.EnableRelationshipCommand.CanExecute(rel1));
        Assert.True(vm.DisableRelationshipCommand.CanExecute(rel1));

        // 1. Duplicate -> exact copy without suffix, starts disabled, inserted immediately after source
        vm.DuplicateRelationshipCommand.Execute(rel1);
        Assert.Equal(2, vm.BibleRelationships.Count);
        var rel2 = vm.BibleRelationships[1];
        Assert.NotEqual(rel1.Id, rel2.Id);
        Assert.Equal("アリス", rel2.FromCharacterName);
        Assert.Equal("レオン", rel2.ToCharacterName);
        Assert.Equal("敵対", rel2.RelationType);
        Assert.Equal("REL_EARLY_HOSTILE_DESC", rel2.Description);
        Assert.DoesNotContain("コピー", rel2.RelationType);
        Assert.False(rel2.IsEnabled);
        Assert.True(rel2.IsDisabled);
        Assert.True(rel2.CardOpacity < 1.0);
        Assert.True(vm.EnableRelationshipCommand.CanExecute(rel2));
        Assert.False(vm.DisableRelationshipCommand.CanExecute(rel2));

        // Edit disabled duplicate independently -> original untouched
        rel2.RelationType = "共闘";
        rel2.Description = "REL_ALLY_DESC";
        Assert.Equal("敵対", rel1.RelationType);
        Assert.Equal("REL_EARLY_HOSTILE_DESC", rel1.Description);

        // Duplicate rel2 into rel3 for the same character pair
        var rel3 = vm.DuplicateRelationship(rel2)!;
        rel3.RelationType = "秘密の契約";
        rel3.Description = "REL_SECRET_PACT_DESC";

        // 2. CheckBox toggle (direct IsEnabled property setter) and menu command stay synchronized & persist immediately
        rel2.IsEnabled = true; // simulates CheckBox checked
        Assert.True(rel2.IsEnabled);
        Assert.Equal(1.0, rel2.CardOpacity);
        Assert.False(vm.EnableRelationshipCommand.CanExecute(rel2));
        Assert.True(vm.DisableRelationshipCommand.CanExecute(rel2));

        vm.EnableRelationshipCommand.Execute(rel3); // simulates ⋯ menu Enable
        Assert.True(rel3.IsEnabled);

        rel1.IsEnabled = false; // simulates CheckBox unchecked
        Assert.False(rel1.IsEnabled);
        Assert.True(vm.EnableRelationshipCommand.CanExecute(rel1));
        Assert.False(vm.DisableRelationshipCommand.CanExecute(rel1));

        // Both rel2 and rel3 remain enabled simultaneously for the same pair (no auto-disable or auto-merge)
        Assert.False(rel1.IsEnabled);
        Assert.True(rel2.IsEnabled);
        Assert.True(rel3.IsEnabled);

        // 3. Reload in fresh MainViewModel -> persisted states restored cleanly
        var vmReloaded = new MainViewModel(paths);
        vmReloaded.ActiveTab = "Bible";
        Assert.Equal(3, vmReloaded.BibleRelationships.Count);
        Assert.False(vmReloaded.BibleRelationships[0].IsEnabled);
        Assert.Equal("敵対", vmReloaded.BibleRelationships[0].RelationType);
        Assert.True(vmReloaded.BibleRelationships[1].IsEnabled);
        Assert.Equal("共闘", vmReloaded.BibleRelationships[1].RelationType);
        Assert.True(vmReloaded.BibleRelationships[2].IsEnabled);
        Assert.Equal("秘密の契約", vmReloaded.BibleRelationships[2].RelationType);

        // 4. AI prompt filtering (shared by Antigravity CLI & Ollama): includes rel2 & rel3, excludes rel1
        var loadedNovel = vmReloaded.SelectedNovel!.Model;
        var ctx = StoryBibleService.BuildPromptContext(loadedNovel);
        Assert.DoesNotContain("REL_EARLY_HOSTILE_DESC", ctx);
        Assert.Contains("REL_ALLY_DESC", ctx);
        Assert.Contains("REL_SECRET_PACT_DESC", ctx);

        string? capturedOllamaBody = null;
        using var http = new HttpClient(new StubHandler(async (req, ct) =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/show")
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"model_info":{"qwen2.context_length":32768}}""", Encoding.UTF8, "application/json") };
            capturedOllamaBody = await req.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"model":"qwen2.5:14b","message":{"role":"assistant","content":"{\"reply\":\"ok\",\"suggestedOutlineSnippet\":\"\"}"},"done":true,"done_reason":"stop"}""" + "\n", Encoding.UTF8, "application/x-ndjson")
            };
        }));
        var ai = new NovelAiService(new AntigravityCliRunner(paths), new DpapiSecretStore(paths.SecretsFilePath), ollamaClient: new OllamaClient(http));
        var ollamaSettings = new AppSettings { TextAiProvider = TextAiProviderKind.Ollama, OllamaModel = "qwen2.5:14b" };
        await ai.ConsultStoryAsync(new ConsultationRequest { Novel = loadedNovel, CurrentEpisode = ep, UserMessage = "相談" }, ollamaSettings);
        Assert.NotNull(capturedOllamaBody);
        Assert.DoesNotContain("REL_EARLY_HOSTILE_DESC", capturedOllamaBody);
        Assert.Contains("REL_ALLY_DESC", capturedOllamaBody);
        Assert.Contains("REL_SECRET_PACT_DESC", capturedOllamaBody);

        // 5. AdoptCandidate prefers enabled relationship over disabled historical one
        StoryBibleService.AdoptCandidate(loadedNovel.Bible, new SettingCandidate
        {
            Kind = SettingCandidateKind.Relationship,
            Name = "アリス",
            ExtraField1 = "レオン",
            ExtraField2 = "信頼する相棒",
            Details = "背を預け合う仲になった"
        });
        Assert.DoesNotContain("背を預け合う仲になった", loadedNovel.Bible.Relationships[0].Description);
        Assert.Contains("背を預け合う仲になった", loadedNovel.Bible.Relationships[1].Description);

        // 6. Delete removes only the targeted card and persists
        vmReloaded.DeleteRelationship(vmReloaded.BibleRelationships[0]);
        Assert.Equal(2, vmReloaded.BibleRelationships.Count);
        Assert.DoesNotContain(vmReloaded.BibleRelationships, r => r.RelationType == "敵対");

        var vmAfterDelete = new MainViewModel(paths);
        vmAfterDelete.ActiveTab = "Bible";
        Assert.Equal(2, vmAfterDelete.BibleRelationships.Count);
    }

    [Fact]
    public void TimelineEventCard_LegacyJsonWithoutIsEnabled_DefaultsToEnabled()
    {
        const string legacyJson = """
        {
          "Id": "ev-legacy01",
          "EpisodeLabel": "第1話",
          "Title": "王都到着",
          "Description": "主人公が王都へ到着する",
          "CharacterChanges": "アリスの決意が固まる"
        }
        """;

        var ev = JsonSerializer.Deserialize<TimelineEvent>(legacyJson);
        Assert.NotNull(ev);
        Assert.True(ev!.IsEnabled);
        Assert.Equal("王都到着", ev.Title);
    }

    [Fact]
    public async Task TimelineEventCard_DuplicateCheckBoxMenuSyncPersistenceAiFilterAndDelete()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);
        var novel = new NovelProject { Title = "年表カードテスト" };
        novel.Bible.TimelineEvents.Add(new TimelineEvent
        {
            EpisodeLabel = "第1話",
            Title = "白銀塔の崩落",
            Description = "TIMELINE_OLD_DESC",
            CharacterChanges = "TIMELINE_OLD_CHANGES"
        });
        var ep = new NovelEpisode { NovelId = novel.Id, EpisodeNumber = 1, Title = "第一話", BodyText = "本文" };
        repo.SaveNovel(novel, [ep]);
        repo.SaveEpisode(novel, ep);

        var vm = new MainViewModel(paths);
        vm.ActiveTab = "Bible";
        vm.ActiveBibleTab = "Timeline";

        var ev1 = Assert.Single(vm.BibleTimelineEvents);
        Assert.True(ev1.IsEnabled);
        Assert.Equal(1.0, ev1.CardOpacity);
        Assert.False(vm.EnableTimelineEventCommand.CanExecute(ev1));
        Assert.True(vm.DisableTimelineEventCommand.CanExecute(ev1));

        // 1. Duplicate -> exact copy without suffix, starts disabled, inserted immediately after source
        vm.DuplicateTimelineEventCommand.Execute(ev1);
        Assert.Equal(2, vm.BibleTimelineEvents.Count);
        var ev2 = vm.BibleTimelineEvents[1];
        Assert.NotEqual(ev1.Id, ev2.Id);
        Assert.Equal("第1話", ev2.EpisodeLabel);
        Assert.Equal("白銀塔の崩落", ev2.Title);
        Assert.Equal("TIMELINE_OLD_DESC", ev2.Description);
        Assert.Equal("TIMELINE_OLD_CHANGES", ev2.CharacterChanges);
        Assert.DoesNotContain("コピー", ev2.Title);
        Assert.False(ev2.IsEnabled);
        Assert.True(ev2.IsDisabled);
        Assert.True(ev2.CardOpacity < 1.0);
        Assert.True(vm.EnableTimelineEventCommand.CanExecute(ev2));
        Assert.False(vm.DisableTimelineEventCommand.CanExecute(ev2));

        // Edit disabled duplicate independently -> original untouched
        ev2.Description = "TIMELINE_REVISED_DESC";
        ev2.CharacterChanges = "TIMELINE_REVISED_CHANGES";
        Assert.Equal("TIMELINE_OLD_DESC", ev1.Description);
        Assert.Equal("TIMELINE_OLD_CHANGES", ev1.CharacterChanges);

        // Duplicate ev2 into ev3 (same title & episode)
        var ev3 = vm.DuplicateTimelineEvent(ev2)!;
        ev3.Description = "TIMELINE_SIDE_PERSPECTIVE_DESC";
        ev3.CharacterChanges = "TIMELINE_SIDE_CHANGES";

        // 2. CheckBox toggle & menu commands stay synchronized and persist immediately
        ev2.IsEnabled = true; // simulates CheckBox checked
        Assert.True(ev2.IsEnabled);
        Assert.Equal(1.0, ev2.CardOpacity);
        Assert.False(vm.EnableTimelineEventCommand.CanExecute(ev2));
        Assert.True(vm.DisableTimelineEventCommand.CanExecute(ev2));

        vm.EnableTimelineEventCommand.Execute(ev3); // simulates ⋯ menu Enable
        Assert.True(ev3.IsEnabled);

        ev1.IsEnabled = false; // simulates CheckBox unchecked
        Assert.False(ev1.IsEnabled);
        Assert.True(vm.EnableTimelineEventCommand.CanExecute(ev1));
        Assert.False(vm.DisableTimelineEventCommand.CanExecute(ev1));

        // Both ev2 and ev3 remain enabled simultaneously
        Assert.False(ev1.IsEnabled);
        Assert.True(ev2.IsEnabled);
        Assert.True(ev3.IsEnabled);

        // 3. Reload in fresh MainViewModel -> persisted states restored cleanly
        var vmReloaded = new MainViewModel(paths);
        vmReloaded.ActiveTab = "Bible";
        Assert.Equal(3, vmReloaded.BibleTimelineEvents.Count);
        Assert.False(vmReloaded.BibleTimelineEvents[0].IsEnabled);
        Assert.Equal("TIMELINE_OLD_DESC", vmReloaded.BibleTimelineEvents[0].Description);
        Assert.True(vmReloaded.BibleTimelineEvents[1].IsEnabled);
        Assert.Equal("TIMELINE_REVISED_DESC", vmReloaded.BibleTimelineEvents[1].Description);
        Assert.True(vmReloaded.BibleTimelineEvents[2].IsEnabled);
        Assert.Equal("TIMELINE_SIDE_PERSPECTIVE_DESC", vmReloaded.BibleTimelineEvents[2].Description);

        // 4. AI prompt filtering (shared by Antigravity CLI & Ollama): includes ev2 & ev3, excludes ev1
        var loadedNovel = vmReloaded.SelectedNovel!.Model;
        var ctx = StoryBibleService.BuildPromptContext(loadedNovel);
        Assert.DoesNotContain("TIMELINE_OLD_DESC", ctx);
        Assert.DoesNotContain("TIMELINE_OLD_CHANGES", ctx);
        Assert.Contains("TIMELINE_REVISED_DESC", ctx);
        Assert.Contains("TIMELINE_REVISED_CHANGES", ctx);
        Assert.Contains("TIMELINE_SIDE_PERSPECTIVE_DESC", ctx);

        string? capturedOllamaBody = null;
        using var http = new HttpClient(new StubHandler(async (req, ct) =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/show")
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"model_info":{"qwen2.context_length":32768}}""", Encoding.UTF8, "application/json") };
            capturedOllamaBody = await req.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"model":"qwen2.5:14b","message":{"role":"assistant","content":"{\"reply\":\"ok\",\"suggestedOutlineSnippet\":\"\"}"},"done":true,"done_reason":"stop"}""" + "\n", Encoding.UTF8, "application/x-ndjson")
            };
        }));
        var ai = new NovelAiService(new AntigravityCliRunner(paths), new DpapiSecretStore(paths.SecretsFilePath), ollamaClient: new OllamaClient(http));
        var ollamaSettings = new AppSettings { TextAiProvider = TextAiProviderKind.Ollama, OllamaModel = "qwen2.5:14b" };
        await ai.ConsultStoryAsync(new ConsultationRequest { Novel = loadedNovel, CurrentEpisode = ep, UserMessage = "相談" }, ollamaSettings);
        Assert.NotNull(capturedOllamaBody);
        Assert.DoesNotContain("TIMELINE_OLD_DESC", capturedOllamaBody);
        Assert.Contains("TIMELINE_REVISED_DESC", capturedOllamaBody);
        Assert.Contains("TIMELINE_SIDE_PERSPECTIVE_DESC", capturedOllamaBody);

        // 5. Delete removes only the targeted card and persists
        vmReloaded.DeleteTimelineEvent(vmReloaded.BibleTimelineEvents[0]);
        Assert.Equal(2, vmReloaded.BibleTimelineEvents.Count);
        Assert.DoesNotContain(vmReloaded.BibleTimelineEvents, ev => ev.Description == "TIMELINE_OLD_DESC");

        var vmAfterDelete = new MainViewModel(paths);
        vmAfterDelete.ActiveTab = "Bible";
        Assert.Equal(2, vmAfterDelete.BibleTimelineEvents.Count);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            handler(request, cancellationToken);
    }
}
