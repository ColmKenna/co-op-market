using System.Text.RegularExpressions;
using CoopMarket.Web.TagHelpers;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace CoopMarket.Api.UnitTests;

public sealed class ValidationMessageIdTagHelperTests
{
    private sealed class SampleFormModel
    {
        public string Title { get; set; } = string.Empty;
        public string SelectedRoles { get; set; } = string.Empty;
    }

    [Fact]
    public void Order_Is1000_SoBuiltInValidationMessageTagHelperRunsFirst()
    {
        var helper = new ValidationMessageIdTagHelper();

        Assert.Equal(1000, helper.Order);
    }

    [Fact]
    public void Process_OmittedId_AssignsSanitizedFullNameErrorId()
    {
        (ValidationMessageIdTagHelper helper, TagHelperContext context, TagHelperOutput output) =
            CreateHelper(nameof(SampleFormModel.Title), "Input.Title");

        helper.Process(context, output);

        Assert.Equal("Input_Title-error", output.Attributes["id"].Value);
    }

    [Fact]
    public void Process_WithHtmlFieldPrefix_AssignsPrefixedSanitizedErrorId()
    {
        (ValidationMessageIdTagHelper helper, TagHelperContext context, TagHelperOutput output) =
            CreateHelper(nameof(SampleFormModel.Title), "Title", htmlFieldPrefix: "Input");

        helper.Process(context, output);

        Assert.Equal("Input_Title-error", output.Attributes["id"].Value);
    }

    [Fact]
    public void Process_ExplicitIdPresent_PreservesExplicitIdVerbatim()
    {
        var initialAttributes = new TagHelperAttributeList
        {
            { "id", "custom-title-error" }
        };
        (ValidationMessageIdTagHelper helper, TagHelperContext context, TagHelperOutput output) =
            CreateHelper(nameof(SampleFormModel.Title), "Input.Title", initialAttributes);

        helper.Process(context, output);

        Assert.Equal("custom-title-error", output.Attributes["id"].Value);
    }

    [Fact]
    public void Process_NullViewContextOrFor_DoesNotAddId()
    {
        (ValidationMessageIdTagHelper helper, TagHelperContext context, TagHelperOutput output) =
            CreateHelper(nameof(SampleFormModel.Title), "Title");
        helper.ViewContext = null;

        helper.Process(context, output);

        Assert.False(output.Attributes.ContainsName("id"));

        var nullForHelper = new ValidationMessageIdTagHelper
        {
            For = null,
            ViewContext = new ViewContext
            {
                ViewData = new ViewDataDictionary<SampleFormModel>(new EmptyModelMetadataProvider(), new ModelStateDictionary())
            }
        };
        var nullForOutput = new TagHelperOutput(
            "span",
            new TagHelperAttributeList(),
            (_, _) => Task.FromResult<TagHelperContent>(new DefaultTagHelperContent()));

        nullForHelper.Process(context, nullForOutput);

        Assert.False(nullForOutput.Attributes.ContainsName("id"));
    }

    [Fact]
    public void WebFormControls_HaveMatchingMessagesAndDistinctRadioIds()
    {
        string pages = Path.Combine(FindRepositoryRoot(), "src", "CoopMarket.Web", "Pages");
        foreach (string file in Directory.EnumerateFiles(pages, "*.cshtml", SearchOption.AllDirectories))
        {
            string markup = File.ReadAllText(file);
            var radioIds = new HashSet<string>();
            foreach (Match match in Regex.Matches(markup, @"<(?:input|select|textarea)\b[^>]*>"))
            {
                string tag = match.Value;
                if (tag.Contains("type=\"hidden\""))
                    continue;

                string field = Regex.Match(tag, @"\basp-for=""([^""]+)""").Groups[1].Value;
                if (field.Length > 0)
                {
                    Assert.True(markup.Contains($"asp-validation-for=\"{field}\""), $"{file} lacks a message for {field}");
                    if (tag.Contains("type=\"radio\""))
                    {
                        string id = Regex.Match(tag, @"\sid=""([^""]+)""").Groups[1].Value;
                        Assert.True(id.Length > 0 && radioIds.Add(id), $"{file} has a missing or duplicate radio id in {tag}");
                    }
                }
                else if (Regex.IsMatch(tag, @"\sid=""[^""]*@[^""]*""") && Regex.IsMatch(tag, @"\sname=""[a-zA-Z]"))
                {
                    // Repeated rows have dynamic IDs but post the same field name.
                    Assert.True(tag.Contains("asp-validation-aria=\"false\"") || tag.Contains("asp-validation-error-id="),
                        $"{file} needs a row or group error target for {tag}");
                }
            }
        }
    }

    [Fact]
    public void AllWebRazorPageValidationSpans_ResolveToDeterministicErrorIds()
    {
        string pagesDirectory = Path.Combine(FindRepositoryRoot(), "src", "CoopMarket.Web", "Pages");
        string[] razorFiles = Directory.GetFiles(pagesDirectory, "*.cshtml", SearchOption.AllDirectories);
        Assert.NotEmpty(razorFiles);

        var spanRegex = new Regex(
            @"<span\b[^>]*\basp-validation-for\s*=\s*""([^""]+)""[^>]*>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        var idRegex = new Regex(@"\bid\s*=\s*""([^""]*)""", RegexOptions.IgnoreCase);

        int spanCount = 0;
        var failures = new List<string>();

        foreach (string file in razorFiles)
        {
            string relativePath = Path.GetRelativePath(pagesDirectory, file);
            string content = File.ReadAllText(file);

            foreach (Match spanMatch in spanRegex.Matches(content))
            {
                spanCount++;
                string tag = spanMatch.Value;
                string fieldExpression = spanMatch.Groups[1].Value.Trim();
                Match idMatch = idRegex.Match(tag);

                if (idMatch.Success)
                {
                    string explicitId = idMatch.Groups[1].Value.Trim();
                    if (string.IsNullOrEmpty(explicitId) || !explicitId.EndsWith("-error", StringComparison.OrdinalIgnoreCase))
                        failures.Add($"{relativePath}: explicit id '{explicitId}' on asp-validation-for=\"{fieldExpression}\" must end with '-error'.");
                }
                else
                {
                    (ValidationMessageIdTagHelper helper, TagHelperContext context, TagHelperOutput output) =
                        CreateHelper(nameof(SampleFormModel.SelectedRoles), fieldExpression);

                    helper.Process(context, output);

                    string? generatedId = output.Attributes.TryGetAttribute("id", out TagHelperAttribute? attr)
                        ? attr.Value?.ToString()
                        : null;

                    if (string.IsNullOrEmpty(generatedId) || !generatedId.EndsWith("-error", StringComparison.OrdinalIgnoreCase))
                        failures.Add($"{relativePath}: asp-validation-for=\"{fieldExpression}\" failed to generate a '-error' id.");
                }
            }
        }

        Assert.True(spanCount > 0, "Expected at least one asp-validation-for span under src/CoopMarket.Web/Pages.");
        Assert.Empty(failures);

        string rolesMarkup = File.ReadAllText(Path.Combine(pagesDirectory, "Commerce", "Roles.cshtml"));
        Assert.Contains("id=\"SelectedRoles-error\" asp-validation-for=\"SelectedRoles\"", rolesMarkup);
        Assert.Contains("id=\"DefaultRole-error\" asp-validation-for=\"DefaultRole\"", rolesMarkup);

        string wholesalersMarkup = File.ReadAllText(Path.Combine(pagesDirectory, "Commerce", "Wholesalers.cshtml"));
        Assert.Contains("id=\"query-error\" asp-validation-for=\"Query\"", wholesalersMarkup);
    }

    private static (ValidationMessageIdTagHelper Helper, TagHelperContext Context, TagHelperOutput Output) CreateHelper(
        string propertyName,
        string fieldName,
        TagHelperAttributeList? initialAttributes = null,
        string? htmlFieldPrefix = null)
    {
        var metadataProvider = new EmptyModelMetadataProvider();
        ModelMetadata containerMetadata = metadataProvider.GetMetadataForType(typeof(SampleFormModel));
        ModelMetadata propertyMetadata = metadataProvider.GetMetadataForProperty(typeof(SampleFormModel), propertyName);
        var modelExplorer = new ModelExplorer(
            metadataProvider,
            new ModelExplorer(metadataProvider, containerMetadata, new SampleFormModel()),
            propertyMetadata,
            string.Empty);

        var viewData = new ViewDataDictionary<SampleFormModel>(metadataProvider, new ModelStateDictionary());
        if (!string.IsNullOrEmpty(htmlFieldPrefix))
            viewData.TemplateInfo.HtmlFieldPrefix = htmlFieldPrefix;

        var viewContext = new ViewContext { ViewData = viewData };

        var helper = new ValidationMessageIdTagHelper
        {
            For = new ModelExpression(fieldName, modelExplorer),
            ViewContext = viewContext
        };

        TagHelperAttributeList attributes = initialAttributes ?? new TagHelperAttributeList();
        var context = new TagHelperContext("span", attributes, new Dictionary<object, object>(), "validation-msg-id-test");
        var output = new TagHelperOutput(
            "span",
            new TagHelperAttributeList(attributes),
            (_, _) => Task.FromResult<TagHelperContent>(new DefaultTagHelperContent()));

        return (helper, context, output);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "CoopMarket.slnx")))
                return directory.FullName;

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate repository root containing CoopMarket.slnx.");
    }
}
