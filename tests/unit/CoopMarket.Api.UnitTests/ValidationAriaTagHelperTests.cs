using CoopMarket.Web.TagHelpers;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace CoopMarket.Api.UnitTests;

public sealed class ValidationAriaTagHelperTests
{
    private sealed class SampleFormModel
    {
        public string Title { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public int DaysOpen { get; set; }
    }

    [Fact]
    public void Order_Is1000_SoBuiltInFormTagHelpersRunFirst()
    {
        var helper = new ValidationAriaTagHelper();

        Assert.Equal(1000, helper.Order);
    }

    [Fact]
    public void Process_ValidNameBasedField_DoesNotAddAriaInvalidErrorClassOrModifyDescribedBy()
    {
        var attrs = new TagHelperAttributeList
        {
            { "id", "title" },
            { "name", "title" },
            { "aria-describedby", "title-hint title-error" }
        };
        (ValidationAriaTagHelper helper, TagHelperContext context, TagHelperOutput output) =
            CreateNameHelper("input", attrs);

        helper.Process(context, output);

        Assert.False(output.Attributes.ContainsName("aria-invalid"));
        Assert.False(output.Attributes.ContainsName("class"));
        Assert.Equal("title-hint title-error", output.Attributes["aria-describedby"].Value);
    }

    [Theory]
    [InlineData("input", "useBy", "UseBy", "useBy")]
    [InlineData("textarea", "description", "Description", "description")]
    [InlineData("select", "daysOpen", "DaysOpen", "daysOpen")]
    public void Process_InvalidNameBasedControl_MatchesCaseInsensitivelyAndEmitsAriaInvalidErrorClassAndErrorId(
        string tagName,
        string nameAttribute,
        string modelStateKey,
        string elementId)
    {
        var attrs = new TagHelperAttributeList
        {
            { "id", elementId },
            { "name", nameAttribute }
        };
        (ValidationAriaTagHelper helper, TagHelperContext context, TagHelperOutput output) =
            CreateNameHelper(tagName, attrs, modelStateKey, "Field is invalid.");

        helper.Process(context, output);

        Assert.Equal("true", output.Attributes["aria-invalid"].Value);
        Assert.Equal("input-validation-error", output.Attributes["class"].Value);
        Assert.Equal($"{elementId}-error", output.Attributes["aria-describedby"].Value);
    }

    [Fact]
    public void Process_InvalidFieldWithExistingErrorTokenInDescribedBy_PreservesDescribedByVerbatim()
    {
        var attrs = new TagHelperAttributeList
        {
            { "id", "title" },
            { "name", "title" },
            { "aria-describedby", "title-hint title-error" }
        };
        (ValidationAriaTagHelper helper, TagHelperContext context, TagHelperOutput output) =
            CreateNameHelper("input", attrs, "Title", "Title is required.");

        helper.Process(context, output);

        Assert.Equal("true", output.Attributes["aria-invalid"].Value);
        Assert.Equal("input-validation-error", output.Attributes["class"].Value);
        Assert.Equal("title-hint title-error", output.Attributes["aria-describedby"].Value);
    }

    [Fact]
    public void Process_InvalidFieldWithExistingHelpTokenOnly_AppendsDerivedErrorId()
    {
        var attrs = new TagHelperAttributeList
        {
            { "id", "place" },
            { "name", "place" },
            { "aria-describedby", new HtmlString("place-hint") }
        };
        (ValidationAriaTagHelper helper, TagHelperContext context, TagHelperOutput output) =
            CreateNameHelper("input", attrs, "Place", "Choose a town or village.");

        helper.Process(context, output);

        Assert.Equal("true", output.Attributes["aria-invalid"].Value);
        Assert.Equal("input-validation-error", output.Attributes["class"].Value);
        Assert.Equal("place-hint place-error", output.Attributes["aria-describedby"].Value);
    }

    [Fact]
    public void Process_InvalidFieldWithExistingClasses_AppendsErrorClassWithoutDuplicating()
    {
        var attrs = new TagHelperAttributeList
        {
            { "id", "title" },
            { "name", "title" },
            { "class", new HtmlString("field-input custom") }
        };
        (ValidationAriaTagHelper helper, TagHelperContext context, TagHelperOutput output) =
            CreateNameHelper("input", attrs, "Title", "Required.");

        helper.Process(context, output);

        Assert.Equal("field-input custom input-validation-error", output.Attributes["class"].Value);
    }

    [Fact]
    public void Process_InvalidAspForFieldWithExistingErrorClass_DoesNotDuplicateErrorClass()
    {
        var attrs = new TagHelperAttributeList
        {
            { "id", "custom-control" },
            { "class", "input-validation-error" }
        };
        (ValidationAriaTagHelper helper, TagHelperContext context, TagHelperOutput output) =
            CreateAspForHelper(
                "input",
                nameof(SampleFormModel.Title),
                "Title",
                modelError: "Title is required.",
                initialAttributes: attrs,
                htmlFieldPrefix: "Input");

        helper.Process(context, output);

        Assert.Equal("true", output.Attributes["aria-invalid"].Value);
        Assert.Equal("input-validation-error", output.Attributes["class"].Value);
        Assert.Equal("Input_Title-error", output.Attributes["aria-describedby"].Value);
    }

    [Fact]
    public void Process_ValidAspForField_DoesNotAddAriaInvalidOrErrorClass()
    {
        var attrs = new TagHelperAttributeList
        {
            { "id", "Title" },
            { "aria-describedby", "title-hint" }
        };
        (ValidationAriaTagHelper helper, TagHelperContext context, TagHelperOutput output) =
            CreateAspForHelper("input", nameof(SampleFormModel.Title), "Title", modelError: null, initialAttributes: attrs);

        helper.Process(context, output);

        Assert.False(output.Attributes.ContainsName("aria-invalid"));
        Assert.False(output.Attributes.ContainsName("class"));
        Assert.Equal("title-hint", output.Attributes["aria-describedby"].Value);
    }

    [Theory]
    [InlineData("hidden")]
    [InlineData("submit")]
    [InlineData("button")]
    [InlineData("HIDDEN")]
    public void Process_IgnoredInputTypes_AreSkippedEvenWhenModelStateHasError(string inputType)
    {
        var attrs = new TagHelperAttributeList
        {
            { "type", inputType },
            { "id", "id" },
            { "name", "id" }
        };
        (ValidationAriaTagHelper helper, TagHelperContext context, TagHelperOutput output) =
            CreateNameHelper("input", attrs, "Id", "Invalid.");

        helper.Process(context, output);

        Assert.False(output.Attributes.ContainsName("aria-invalid"));
        Assert.False(output.Attributes.ContainsName("class"));
        Assert.False(output.Attributes.ContainsName("aria-describedby"));
    }

    [Fact]
    public void Process_InvalidNameBasedFieldWithoutId_FallsBackToSanitizedKeyErrorId()
    {
        var attrs = new TagHelperAttributeList
        {
            { "name", "Input.Title" }
        };
        (ValidationAriaTagHelper helper, TagHelperContext context, TagHelperOutput output) =
            CreateNameHelper("input", attrs, "Input.Title", "Invalid.");

        helper.Process(context, output);

        Assert.Equal("true", output.Attributes["aria-invalid"].Value);
        Assert.Equal("input-validation-error", output.Attributes["class"].Value);
        Assert.Equal("Input_Title-error", output.Attributes["aria-describedby"].Value);
    }

    [Theory]
    [InlineData(true, "Choose one.", "hint Positions-error")]
    [InlineData(false, "Choose one.", "hint")]
    [InlineData(true, null, "hint")]
    public void Process_GroupErrorIsLinkedOnlyForInvalidParticipatingControls(bool enabled, string? error, string expected)
    {
        var attributes = new TagHelperAttributeList
        {
            { "id", "line-0" }, { "name", "Positions" }, { "aria-describedby", "hint" }
        };
        var (helper, context, output) = CreateNameHelper("input", attributes, "Positions", error);
        helper.ApplyValidationAria = enabled;
        helper.ErrorId = "Positions-error";

        helper.Process(context, output);

        Assert.Equal(expected, output.Attributes["aria-describedby"].Value);
        Assert.Equal(enabled && error is not null, output.Attributes.ContainsName("aria-invalid"));
        Assert.Equal(enabled && error is not null, output.Attributes.ContainsName("class"));
    }

    private static (ValidationAriaTagHelper Helper, TagHelperContext Context, TagHelperOutput Output) CreateNameHelper(
        string tagName,
        TagHelperAttributeList attributes,
        string? modelErrorKey = null,
        string? modelError = null)
    {
        var viewData = new ViewDataDictionary<SampleFormModel>(new EmptyModelMetadataProvider(), new ModelStateDictionary());
        var viewContext = new ViewContext { ViewData = viewData };
        if (modelErrorKey is not null && modelError is not null)
            viewContext.ModelState.AddModelError(modelErrorKey, modelError);

        var helper = new ValidationAriaTagHelper
        {
            ViewContext = viewContext
        };

        var context = new TagHelperContext(tagName, attributes, new Dictionary<object, object>(), "test-id");
        var output = new TagHelperOutput(
            tagName,
            new TagHelperAttributeList(attributes),
            (_, _) => Task.FromResult<TagHelperContent>(new DefaultTagHelperContent()));

        return (helper, context, output);
    }

    private static (ValidationAriaTagHelper Helper, TagHelperContext Context, TagHelperOutput Output) CreateAspForHelper(
        string tagName,
        string propertyName,
        string fieldName,
        string? modelError = null,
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
        string fullFieldName = viewData.TemplateInfo.GetFullHtmlFieldName(fieldName);
        if (modelError is not null)
            viewContext.ModelState.AddModelError(fullFieldName, modelError);

        var helper = new ValidationAriaTagHelper
        {
            For = new ModelExpression(fieldName, modelExplorer),
            ViewContext = viewContext
        };

        TagHelperAttributeList attributes = initialAttributes ?? new TagHelperAttributeList();
        var context = new TagHelperContext(tagName, attributes, new Dictionary<object, object>(), "asp-for-test-id");
        var output = new TagHelperOutput(
            tagName,
            new TagHelperAttributeList(attributes),
            (_, _) => Task.FromResult<TagHelperContent>(new DefaultTagHelperContent()));

        return (helper, context, output);
    }
}
