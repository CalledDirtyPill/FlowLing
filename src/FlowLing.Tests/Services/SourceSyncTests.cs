using FlowLing.Core.Engines;
using FlowLing.Core.Models;
using FlowLing.Core.Services;
using Xunit;

namespace FlowLing.Tests.Services;

public class SourceSyncTests
{
    [Fact]
    public void No_edit_needs_no_model_and_keeps_the_source()
    {
        var plan = SourceSyncPlan.Create("你好。\r\n再见。", "Hello.\r\nBye.", "Hello.\r\nBye.");

        Assert.True(plan.IsLocalOnly);
        Assert.Equal("你好。\r\n再见。", plan.Apply([]).Text);
    }

    [Fact]
    public void Only_the_edited_line_is_sent_and_other_lines_stay_byte_identical()
    {
        const string source = "第一段，保持不变。\r\n第二段原文。\r\n  第三段带缩进。";
        var plan = SourceSyncPlan.Create(source,
            "First paragraph.\r\nSecond paragraph.\r\n  Third, indented.",
            "First paragraph.\r\nSecond paragraph, revised.\r\n  Third, indented.");

        var segment = Assert.Single(plan.Segments);
        Assert.Equal("第二段原文。", segment.Source);
        Assert.Equal("Second paragraph.", segment.PreviousTranslation);
        Assert.Equal("Second paragraph, revised.", segment.EditedTranslation);
        Assert.Equal("第一段，保持不变。\r\n第二段修订稿。\r\n  第三段带缩进。", plan.Apply(["第二段修订稿。"]).Text);
    }

    [Fact]
    public void Inside_a_long_paragraph_only_the_edited_sentence_is_sent()
    {
        const string source = "我们今天发布新版本。它修复了三个问题。欢迎试用！";
        var plan = SourceSyncPlan.Create(source,
            "We release a new version today. It fixes three issues. Give it a try!",
            "We release a new version today. It fixes four issues. Give it a try!");

        var segment = Assert.Single(plan.Segments);
        Assert.Equal("它修复了三个问题。", segment.Source);
        Assert.Equal("It fixes four issues.", segment.EditedTranslation);
        Assert.Equal("我们今天发布新版本。它修复了四个问题。欢迎试用！", plan.Apply(["它修复了四个问题。"]).Text);
    }

    [Fact]
    public void Sentence_split_keeps_the_spacing_after_latin_sentences()
    {
        const string source = "First one. Second one. Third one.";
        var plan = SourceSyncPlan.Create(source, "第一句。第二句。第三句。", "第一句。第二句改了。第三句。");

        Assert.Equal("Second one.", Assert.Single(plan.Segments).Source);
        Assert.Equal("First one. Second changed. Third one.", plan.Apply(["Second changed."]).Text);
    }

    [Fact]
    public void Deleted_paragraph_is_removed_without_a_model()
    {
        var plan = SourceSyncPlan.Create("甲\n乙\n丙", "A\nB\nC", "A\nC");

        Assert.True(plan.IsLocalOnly);
        Assert.Equal("甲\n丙", plan.Apply([]).Text);
    }

    [Fact]
    public void Added_paragraph_is_translated_and_inserted_in_place()
    {
        var plan = SourceSyncPlan.Create("甲\n丙", "A\nC", "A\nB\nC");

        var segment = Assert.Single(plan.Segments);
        Assert.Equal("", segment.Source);
        Assert.Equal("B", segment.EditedTranslation);
        Assert.Equal("甲\n乙\n丙", plan.Apply(["乙"]).Text);
    }

    [Fact]
    public void Mismatched_line_structure_falls_back_to_the_whole_text()
    {
        var plan = SourceSyncPlan.Create("一行原文", "Line one\nLine two", "Line one\nLine 2");

        var segment = Assert.Single(plan.Segments);
        Assert.Equal("一行原文", segment.Source);
        Assert.Equal("新的原文", plan.Apply(["新的原文"]).Text);
    }

    [Fact]
    public void Result_marks_only_the_spans_that_changed()
    {
        const string source = "我们今天发布新版本。它修复了三个问题。欢迎试用！";
        var plan = SourceSyncPlan.Create(source,
            "We release a new version today. It fixes three issues. Give it a try!",
            "We release a new version today. It fixes four issues. Give it a try!");

        var result = plan.Apply(["它修复了四个问题。"]);

        var range = Assert.Single(result.ChangedRanges);
        Assert.Equal("它修复了四个问题。", result.Text.Substring(range.Start, range.Length));
        Assert.Equal(1, result.ChangeCount);
    }

    [Fact]
    public void Deleted_paragraphs_count_as_changes_without_a_marked_span()
    {
        var result = SourceSyncPlan.Create("甲\r\n乙\r\n丙", "A\r\nB\r\nC", "A\r\nC").Apply([]);

        Assert.Equal("甲\r\n丙", result.Text);
        Assert.Empty(result.ChangedRanges);
        Assert.Equal(1, result.ChangeCount);
    }

    [Fact]
    public void A_piece_the_model_left_unchanged_is_not_a_change()
    {
        // A punctuation-only edit of the translation may need no change in the source.
        var result = SourceSyncPlan.Create("甲。", "A.", "A!").Apply(["甲。"]);

        Assert.Empty(result.ChangedRanges);
        Assert.Equal(0, result.ChangeCount);
    }

    [Fact]
    public void Ranges_on_later_lines_account_for_crlf()
    {
        var plan = SourceSyncPlan.Create("第一行\r\n第二行", "Line one\r\nLine two", "Line one\r\nLine 2");

        var result = plan.Apply(["第 2 行"]);

        var range = Assert.Single(result.ChangedRanges);
        Assert.Equal("第 2 行", result.Text.Substring(range.Start, range.Length));
    }

    [Fact]
    public void Sentence_count_change_syncs_the_whole_line()
    {
        var plan = SourceSyncPlan.Create("一句。两句。", "One. Two.", "One. Two. Three.");

        Assert.Equal("一句。两句。", Assert.Single(plan.Segments).Source);
    }

    [Fact]
    public void Abbreviations_and_decimals_do_not_split_sentences()
    {
        Assert.Single(SourceSyncPlan.SplitSentences("Use e.g. version 3.14 now."));
    }

    [Fact]
    public void Sync_request_carries_source_old_and_new_with_a_fixed_system_prompt()
    {
        var pm = new PromptManager(new PromptConfig()) { FirstLanguage = "中文", SecondLanguage = "English" };
        var request = pm.CreateSourceSyncRequest(new SourceSyncSegment("它修复了三个问题。", "It fixes three issues.", "It fixes four issues."), "中文");

        var content = TranslationProtocol.BuildUserContent(request);

        Assert.Equal(TranslationMode.SourceSync, request.Mode);
        Assert.Equal(TranslationProtocol.SourceSyncSystemPrompt, request.SystemPrompt);
        Assert.Equal("target=zh; mode=sync\nsource=\"它修复了三个问题。\"\nold=\"It fixes three issues.\"\nnew=\"It fixes four issues.\"", content);
    }

    [Theory]
    [InlineData("中文", "English", "这是原文。", "English", "中文")]
    [InlineData("中文", "English", "This is the source.", "中文", "English")]
    [InlineData("中文", "French", "Ceci est la source.", "中文", "French")]
    public void Source_language_is_resolved_against_the_language_pair(
        string first, string second, string source, string translationTarget, string expected)
    {
        var pm = new PromptManager(new PromptConfig()) { FirstLanguage = first, SecondLanguage = second };

        Assert.Equal(expected, pm.ResolveSourceLanguage(source, translationTarget));
    }

    [Fact]
    public async Task Sync_sends_only_the_changed_sentence_and_rebuilds_the_source()
    {
        var engine = new QueueEngine("{\"kind\":\"translation\",\"target\":\"zh\",\"text\":\"它修复了四个问题。\"}");
        var service = new TranslateService();
        service.RegisterEngine(engine);
        var pm = new PromptManager(new PromptConfig()) { FirstLanguage = "中文", SecondLanguage = "English" };

        var result = await SourceSyncService.SyncAsync(service, pm,
            "我们今天发布新版本。它修复了三个问题。欢迎试用！",
            "We release a new version today. It fixes three issues. Give it a try!",
            "We release a new version today. It fixes four issues. Give it a try!",
            translationTarget: "English", engineId: null, CancellationToken.None);

        Assert.Equal("我们今天发布新版本。它修复了四个问题。欢迎试用！", result.Text);
        var request = Assert.Single(engine.Requests);
        Assert.Equal("它修复了三个问题。", request.SyncSource);
    }

    private sealed class QueueEngine(params string[] responses) : ITranslateEngine
    {
        private readonly Queue<string> _responses = new(responses);
        public List<TranslationRequest> Requests { get; } = [];
        public string Name => "Mock";
        public string ProviderId => "mock";
        public string ModelId => "mock-model";
        public bool IsLocal => false;
        public bool IsConfigured => true;

        public Task<TranslationEngineResponse> Translate(TranslationRequest request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(new TranslationEngineResponse(_responses.Dequeue()));
        }

        public void Dispose() { }
    }
}
