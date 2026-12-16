using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FlowLing.App.Diagnostics;
using Xunit;

namespace FlowLing.Tests.Services;

public class BallDesignContractTests
{
    [Fact]
    public void Ball_runtime_text_uses_localization_and_structured_hint_kinds()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "FlowLing.App", "Windows", "BallWindow.xaml.cs"));

        Assert.Contains("ILocalizationService localization", source);
        Assert.Contains("BallHintKind hintKind", source);
        Assert.DoesNotContain("message.Contains(\"翻译中\"", source);
        Assert.DoesNotContain("Header = \"打开主面板\"", source);
    }
    private static readonly string RepositoryRoot = FindRepositoryRoot();

    [Fact]
    public void Ball_visual_state_names_match_design_document()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "FlowLing.App", "Windows", "BallWindow.xaml.cs"));

        Assert.Contains("TextSelected", source);
        Assert.Contains("LongProcessing", source);
        Assert.DoesNotContain("TextCached", source);
        Assert.DoesNotContain("BallVisualState.Translating", source);
    }

    [Fact]
    public void Ball_source_keeps_semantic_state_name_separate_from_animation_unit()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "FlowLing.App", "Windows", "BallWindow.xaml.cs"));

        Assert.Contains("BallVisualState.TextSelected", source);
        Assert.Contains("StartTextSelectedAnimation", source);
        Assert.Contains("TextSelectedSwirl", source);
    }

    [Fact]
    public void Swirl_rotor_center_uses_1024_canvas_center()
    {
        var xaml = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "FlowLing.App", "Windows", "BallWindow.xaml"));

        var contract = BallGeometryContract.FromXaml(xaml);

        Assert.Equal(0, contract.HtmlViewBox.X, 3);
        Assert.Equal(0, contract.HtmlViewBox.Y, 3);
        Assert.Equal(1024, contract.HtmlViewBox.Width, 3);
        Assert.Equal(1024, contract.HtmlViewBox.Height, 3);
        Assert.Equal(512, contract.HtmlSwirlOrigin.X, 3);
        Assert.Equal(512, contract.HtmlSwirlOrigin.Y, 3);
        Assert.Equal(512, contract.ExpectedCanvasCenter.X, 3);
        Assert.Equal(512, contract.ExpectedCanvasCenter.Y, 3);
        Assert.InRange(Math.Abs(contract.XamlCenter.X - contract.ExpectedCanvasCenter.X), 0, 0.001);
        Assert.InRange(Math.Abs(contract.XamlCenter.Y - contract.ExpectedCanvasCenter.Y), 0, 0.001);
        Assert.DoesNotContain("<TranslateTransform X=\"27.827\" Y=\"109.156\"/>", SwirlRotorBlock(xaml));
        Assert.DoesNotContain("CenterX=\"477\"", xaml);
        Assert.DoesNotContain("CenterY=\"477\"", xaml);
        Assert.DoesNotContain("CenterX=\"461.547\"", xaml);
        Assert.DoesNotContain("CenterY=\"466.901\"", xaml);
    }

    [Fact]
    public void Ball_geometry_probe_arguments_parse_output_directory()
    {
        var args = new[] { "--ball-geometry-probe", "artifacts/ball-geometry" };

        Assert.True(BallGeometryProbeOptions.TryParse(args, out var options));
        Assert.Equal("artifacts/ball-geometry", options.OutputDirectory);
        Assert.False(BallGeometryProbeOptions.TryParse(Array.Empty<string>(), out _));
        Assert.False(BallGeometryProbeOptions.TryParse(new[] { "--ball-geometry-probe" }, out _));
    }

    [Fact]
    public void Swirl_petals_start_from_base_shape_and_animate_into_html_preview_morph()
    {
        var xaml = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "FlowLing.App", "Windows", "BallWindow.xaml"));
        var source = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "FlowLing.App", "Windows", "BallWindow.xaml.cs"));

        Assert.Contains("x:Name=\"SwirlPetal1Translate\" X=\"0\" Y=\"0\"", xaml);
        Assert.Contains("x:Name=\"SwirlPetal1Rotation\" Angle=\"0\"", xaml);
        Assert.Contains("SwirlPoseX = -8.96", source);
        Assert.Contains("SwirlPoseY = -49.19", source);
        Assert.Contains("SwirlPoseAngle = 80", source);
    }

    [Fact]
    public void Swirl_petal_local_transform_order_matches_css_rotate_then_translate()
    {
        var xaml = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "FlowLing.App", "Windows", "BallWindow.xaml"));
        var block = SwirlPetalBlock(xaml, "SwirlPetal1");

        var rotate = block.IndexOf("x:Name=\"SwirlPetal1Rotation\"", StringComparison.Ordinal);
        var translate = block.IndexOf("x:Name=\"SwirlPetal1Translate\"", StringComparison.Ordinal);

        Assert.True(rotate >= 0, "SwirlPetal1Rotation was not found.");
        Assert.True(translate >= 0, "SwirlPetal1Translate was not found.");
        Assert.True(rotate < translate, "WPF must rotate the swirl petal around the CSS transform-origin before translating it.");
    }

    [Fact]
    public void TextSelected_morphs_without_rotation_and_LongProcessing_owns_fast_spin()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "FlowLing.App", "Windows", "BallWindow.xaml.cs"));

        var textSelected = MethodBlock(source, "StartTextSelectedAnimation", "private void StartLongProcessingAnimation");
        var longProcessing = MethodBlock(source, "StartLongProcessingAnimation", "private void ApplyPressedVisual");

        Assert.Contains("AnimateSwirlPetalsToSwirlPose(", textSelected);
        Assert.DoesNotContain("SwirlRotorRotation", textSelected);

        Assert.Contains("AnimateSwirlPetalsToSwirlPose(", longProcessing);
        Assert.Contains("LongProcessingSpinPeriod = TimeSpan.FromSeconds(2.8)", source);
        Assert.Contains("LongProcessingSpinPeriod", longProcessing);
        Assert.Contains("SwirlRotorRotation", longProcessing);
        Assert.Contains("ApplyHoverOverlay();", longProcessing);
    }

    [Fact]
    public void Processing_hints_enter_LongProcessing_when_text_is_cached()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "FlowLing.App", "Windows", "BallWindow.xaml.cs"));
        var block = MethodBlock(source, "GetHintState", "HoverArea_MouseEnter");

        Assert.Contains("BallHintKind.Translating", block);
        Assert.Contains("BallHintKind.Diagnosing", block);
        Assert.Contains("BallVisualState.LongProcessing", block);
        Assert.Contains("string.IsNullOrWhiteSpace(_cachedOriginalText)", block);
        Assert.Contains("BallVisualState.Idle", block);
    }

    [Fact]
    public void No_text_hint_is_a_short_lived_toast_and_is_suppressed_while_context_menu_is_open()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "FlowLing.App", "Windows", "BallWindow.xaml.cs"));
        var showHint = MethodBlock(source, "ShowHint", "ShowBallContextMenu");

        Assert.Contains("hintKind == BallHintKind.NoText", showHint);
        Assert.Contains("ShowNoTextToast", showHint);
        Assert.Contains("TimeSpan.FromMilliseconds(1500)", source);
        Assert.Contains("_isContextMenuOpen", showHint);
        Assert.Contains("return;", showHint);
    }

    [Fact]
    public void Hover_translation_can_request_capture_without_cached_text()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "FlowLing.App", "Windows", "BallWindow.xaml.cs"));
        var hoverEnter = MethodBlock(source, "HoverArea_MouseEnter", "HoverArea_MouseLeave");

        Assert.Contains("ReferenceEquals(sender, BallRoot)", hoverEnter);
        Assert.Contains("TranslationRequested?.Invoke(this, request);", hoverEnter);
        Assert.DoesNotContain("CanRequestTranslationOnHover", source);
    }

    [Fact]
    public void Hover_translation_request_is_cancelled_when_pointer_leaves_ball()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "FlowLing.App", "Windows", "BallWindow.xaml.cs"));
        var hoverEnter = MethodBlock(source, "HoverArea_MouseEnter", "HoverArea_MouseLeave");
        var hoverLeave = MethodBlock(source, "HoverArea_MouseLeave", "Ball_MouseLeftButtonDown");

        Assert.Contains("_hoverTranslationSession.Begin()", hoverEnter);
        Assert.Contains("TranslationRequested?.Invoke(this, request)", hoverEnter);
        Assert.Contains("CancelHoverTranslationIfPointerOutside", hoverLeave);
        Assert.Contains("!BallRoot.IsMouseOver && !PopupRoot.IsMouseOver", source);
        Assert.Contains("_hoverTranslationSession.Cancel()", source);
    }

    [Fact]
    public void Translation_popup_hands_complete_result_to_main_panel_without_truncated_preview()
    {
        var xaml = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "FlowLing.App", "Windows", "BallWindow.xaml"));
        var ballSource = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "FlowLing.App", "Windows", "BallWindow.xaml.cs"));
        var appSource = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "FlowLing.App", "App.xaml.cs"));
        var mainWindowSource = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "FlowLing.App", "Windows", "MainWindow.xaml.cs"));

        Assert.Contains("Content=\"{DynamicResource Ball.Popup.OpenMainPanel}\"", xaml);
        Assert.DoesNotContain("已截断预览", ballSource);
        Assert.DoesNotContain("GetPreviewText", appSource);
        Assert.Contains("TranslationPanelContent", ballSource);
        Assert.Contains("ShowTranslation", appSource);

        var handoff = MethodBlock(mainWindowSource, "ShowTranslation", "TranslateButton_Click");
        Assert.Contains("InputTextBox.Text = content.OriginalText", handoff);
        Assert.Contains("SetOutputText(content.TranslatedText)", handoff);
        Assert.Contains("_lastTranslationText = content.TranslatedText", handoff);
    }

    [Fact]
    public void New_selection_invalidates_previous_main_panel_handoff_content()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "FlowLing.App", "Windows", "BallWindow.xaml.cs"));
        var setCachedText = MethodBlock(source, "SetCachedText", "public void BeginSelection");

        Assert.Contains("if (text == _cachedOriginalText)", setCachedText);
        Assert.Contains("_translationPanelContent = null", setCachedText);
        Assert.Contains("_hasTranslationResult = false", setCachedText);
    }

    private static string SwirlRotorBlock(string xaml)
    {
        const string startToken = "<Canvas x:Name=\"SwirlRotor\"";
        const string endToken = "<Canvas x:Name=\"SwirlRotorShape\"";
        var start = xaml.IndexOf(startToken, StringComparison.Ordinal);
        var end = xaml.IndexOf(endToken, start, StringComparison.Ordinal);

        Assert.True(start >= 0, "SwirlRotor block was not found.");
        Assert.True(end > start, "SwirlRotorShape block was not found after SwirlRotor.");
        return xaml[start..end];
    }

    private static string SwirlPetalBlock(string xaml, string petalName)
    {
        var startToken = $"<Path x:Name=\"{petalName}\"";
        const string endToken = "</Path>";
        var start = xaml.IndexOf(startToken, StringComparison.Ordinal);
        var end = xaml.IndexOf(endToken, start, StringComparison.Ordinal);

        Assert.True(start >= 0, $"{petalName} block was not found.");
        Assert.True(end > start, $"{petalName} block end was not found.");
        return xaml[start..end];
    }

    private static string MethodBlock(string source, string methodName, string nextMemberName)
    {
        var start = source.IndexOf($"private void {methodName}", StringComparison.Ordinal);
        if (start < 0)
            start = source.IndexOf($"private BallVisualState {methodName}", StringComparison.Ordinal);
        if (start < 0)
            start = source.IndexOf($"public void {methodName}", StringComparison.Ordinal);
        var end = source.IndexOf(nextMemberName, start, StringComparison.Ordinal);

        Assert.True(start >= 0, $"{methodName} was not found.");
        Assert.True(end > start, $"{nextMemberName} was not found after {methodName}.");
        return source[start..end];
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, ".git")) &&
                File.Exists(Path.Combine(directory.FullName, "src", "FlowLing.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate FlowLing repository root.");
    }
}

