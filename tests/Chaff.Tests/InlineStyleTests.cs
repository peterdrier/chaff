using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Testing;
using Xunit;

namespace Chaff.Tests;

public class InlineStyleTests
{
    [Fact]
    public Task StyleSettingRealProperties_IsFlagged() => Test("""
        <strong {|#0:style="font-size: 1.3em;"|}>Total</strong>
        <i class="fa-solid fa-location-dot me-2" {|#1:style="color: #dc3545;"|}></i>
        <div {|#2:STYLE='width: 40px; height:40px; width: 50px'|}></div>
        <div {|#3:style=display:none|}></div>
        <div class="progress-bar" {|#4:style="width: @(Model.Percent)%"|}></div>
        <div {|#5:style="--pct: @(Model.Percent)%; margin-top: 0"|}></div>
        <svg><path {|#6:style="-webkit-mask: none"|} /></svg>
        """,
        Expected(0, "'font-size'"),
        Expected(1, "'color'"),
        Expected(2, "'width', 'height'"),
        Expected(3, "'display'"),
        Expected(4, "'width'"),
        Expected(5, "'margin-top'"),
        Expected(6, "'-webkit-mask'"));

    [Fact]
    public Task StyleInsideRazorBlocks_IsFlagged() => Test("""
        @model Dashboard
        @if (Model.Ready)
        {
            <p {|#0:style="padding: 0"|}>@Model.Title</p>
        }
        @foreach (var item in Model.Items)
        {
            <li class="@(item.Active ? "active" : "")" {|#1:style="margin: 0"|} data-id="@item.Id">@item.Name</li>
        }
        """,
        Expected(0, "'padding'"),
        Expected(1, "'margin'"));

    [Fact]
    public Task CustomPropertiesAndCleanMarkup_AreKept() => Test("""
        <div class="login-method-dial" style="--pct: @(Model.ProviderPercent)%;"></div>
        <div style="--a: 1; --b: @Model.B"></div>
        <p class="small text-muted mb-0">Muted</p>
        <li class="list-group-item d-flex flex-wrap align-items-center gap-3 py-3"></li>
        <section class="welcome-hero text-center"></section>
        <i class="fa-solid fa-chart-pie fa-2x mb-2"></i>
        <div class="display-4 fw-bold text-primary"></div>
        <div style=""></div>
        <div style="/* color: red */"></div>
        <div data-style="color: red" asp-style="color: red"></div>
        """);

    [Fact]
    public Task StylesRazorBuildsAtRuntime_AreKept() => Test("""
        <div style="@Model.Style"></div>
        <div style="@(Model.Hidden ? "display: none" : "")"></div>
        <div style="@(Model.Property): 10px"></div>
        <div style="@Html.Raw(Model.Css)"></div>
        <div style=@Model.Style></div>
        """);

    [Fact]
    public Task StyleOutsideMarkupAttributes_IsNotFlagged() => Test("""
        @* <div style="color: red"></div> *@
        <!-- <div style="color: red"></div> -->
        <style>
            .hero { color: red; }
            div[style="color: red"] { }
        </style>
        <script>
            el.innerHTML = '<div style="color: red"></div>';
        </script>
        <p>Set style="color: red" in the theme editor.</p>
        @{
            var count = 3;
            for (var i = 0; i <count; i++) { }
        }
        """);

    [Fact]
    public Task OnlyCshtmlFilesAreRead() => new CSharpCodeFixTest<InlineStyleAnalyzer, EmptyCodeFixProvider, DefaultVerifier>
    {
        TestState =
        {
            Sources = { "class C { }" },
            AdditionalFiles = { ("wwwroot/index.html", "<div style=\"color: red\"></div>") },
        },
    }.RunAsync();

    [Fact]
    public void Rule_IsOffByDefault()
    {
        // Some views, HTML email above all, need inline styles; SLOP0015 is opt-in.
        var descriptor = Assert.Single(new InlineStyleAnalyzer().SupportedDiagnostics);
        Assert.False(descriptor.IsEnabledByDefault);
    }

    private const string ViewPath = "Views/Home/Index.cshtml";

    private static DiagnosticResult Expected(int location, string properties) =>
        new DiagnosticResult(InlineStyleAnalyzer.DiagnosticId, Microsoft.CodeAnalysis.DiagnosticSeverity.Info)
            .WithLocation(location)
            .WithArguments(properties);

    private static Task Test(string view, params DiagnosticResult[] expected)
    {
        var test = new CSharpCodeFixTest<InlineStyleAnalyzer, EmptyCodeFixProvider, DefaultVerifier>
        {
            TestState =
            {
                Sources = { "class C { }" },
                AdditionalFiles = { (ViewPath, view) },
            },
        };
        test.ExpectedDiagnostics.AddRange(expected);
        return test.RunAsync();
    }
}
