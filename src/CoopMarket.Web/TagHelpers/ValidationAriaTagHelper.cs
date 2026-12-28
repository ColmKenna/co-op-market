using System.Collections.Frozen;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace CoopMarket.Web.TagHelpers;

/// <summary>
///     Applies <c>aria-invalid="true"</c>, appends <c>input-validation-error</c> to <c>class</c>,
///     and merges an error ID into <c>aria-describedby</c> whenever <see cref="ViewContext" />
///     contains model state errors for the control's <c>name</c> or <c>asp-for</c> field.
/// </summary>
[HtmlTargetElement("input", Attributes = "name")]
[HtmlTargetElement("select", Attributes = "name")]
[HtmlTargetElement("textarea", Attributes = "name")]
[HtmlTargetElement("input", Attributes = "asp-for")]
[HtmlTargetElement("select", Attributes = "asp-for")]
[HtmlTargetElement("textarea", Attributes = "asp-for")]
public sealed class ValidationAriaTagHelper : TagHelper
{
    private const string ErrorCssClass = "input-validation-error";
    private const string ErrorSuffix = "-error";

    private static readonly FrozenSet<string> IgnoredInputTypes = FrozenSet.Create(
        StringComparer.OrdinalIgnoreCase,
        "hidden",
        "submit",
        "button");

    /// <summary>
    ///     Run after built-in ASP.NET Core form TagHelpers so generated <c>id</c>, <c>name</c>,
    ///     and <c>class</c> attributes are already present on <see cref="TagHelperOutput.Attributes" />.
    /// </summary>
    public override int Order => 1000;

    [HtmlAttributeName("asp-for")]
    public ModelExpression? For { get; set; }

    /// <summary>Use a shared message for controls such as a group of checkboxes.</summary>
    [HtmlAttributeName("asp-validation-error-id")]
    public string? ErrorId { get; set; }

    /// <summary>Repeated forms can handle errors for the submitted row themselves.</summary>
    [HtmlAttributeName("asp-validation-aria")]
    public bool ApplyValidationAria { get; set; } = true;

    [HtmlAttributeNotBound]
    [ViewContext]
    public ViewContext? ViewContext { get; set; }

    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        if (!ApplyValidationAria || ViewContext is null)
            return;

        string? inputType = GetTrimmedAttributeString(output.Attributes, "type")
            ?? GetTrimmedAttributeString(context.AllAttributes, "type");
        if (IsIgnoredInputType(inputType))
            return;

        string? fieldKey = ResolveInvalidModelStateKey(context, output);
        if (fieldKey is null)
            return;

        output.Attributes.SetAttribute("aria-invalid", "true");
        AppendCssClass(output, ErrorCssClass);
        MergeErrorDescribedBy(output, fieldKey);
    }

    private static bool IsIgnoredInputType(string? inputType) =>
        !string.IsNullOrEmpty(inputType) && IgnoredInputTypes.Contains(inputType);

    private string? ResolveInvalidModelStateKey(TagHelperContext context, TagHelperOutput output)
    {
        if (For is not null)
        {
            string fullName = ViewContext!.ViewData.TemplateInfo.GetFullHtmlFieldName(For.Name);
            return HasModelStateErrors(fullName) ? fullName : null;
        }

        string? rawName = GetTrimmedAttributeString(output.Attributes, "name")
            ?? GetTrimmedAttributeString(context.AllAttributes, "name");
        if (string.IsNullOrEmpty(rawName))
            return null;

        if (HasModelStateErrors(rawName))
            return rawName;

        string prefixedName = ViewContext!.ViewData.TemplateInfo.GetFullHtmlFieldName(rawName);
        return !string.Equals(prefixedName, rawName, StringComparison.OrdinalIgnoreCase) &&
            HasModelStateErrors(prefixedName)
            ? prefixedName
            : null;
    }

    private bool HasModelStateErrors(string key) =>
        !string.IsNullOrEmpty(key) &&
        ViewContext!.ModelState.TryGetValue(key, out ModelStateEntry? entry) &&
        entry.Errors.Count > 0;

    private static void AppendCssClass(TagHelperOutput output, string cssClass)
    {
        string existingClass = GetAttributeString(output.Attributes, "class");
        List<string> classes = existingClass
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .ToList();

        if (classes.Contains(cssClass, StringComparer.Ordinal))
            return;

        classes.Add(cssClass);
        output.Attributes.SetAttribute("class", string.Join(" ", classes));
    }

    private void MergeErrorDescribedBy(TagHelperOutput output, string fieldKey)
    {
        string existingDescribedBy = GetAttributeString(output.Attributes, "aria-describedby");
        List<string> tokens = existingDescribedBy
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .ToList();

        if (string.IsNullOrWhiteSpace(ErrorId) && tokens.Any(IsErrorToken))
            return;

        string? errorId = ErrorId?.Trim();
        if (string.IsNullOrEmpty(errorId))
        {
            string? elementId = GetTrimmedAttributeString(output.Attributes, "id");
            errorId = For is null && !string.IsNullOrEmpty(elementId)
                ? $"{elementId}{ErrorSuffix}"
                : CreateSanitizedErrorId(fieldKey);
        }

        if (string.IsNullOrEmpty(errorId) || tokens.Contains(errorId, StringComparer.Ordinal))
            return;

        tokens.Add(errorId);
        output.Attributes.SetAttribute("aria-describedby", string.Join(" ", tokens));
    }

    private static bool IsErrorToken(string token) =>
        token.EndsWith(ErrorSuffix, StringComparison.OrdinalIgnoreCase);

    internal static string? CreateSanitizedErrorId(string fullName)
    {
        string sanitized = TagBuilder.CreateSanitizedId(fullName, "_");
        return string.IsNullOrEmpty(sanitized) ? null : $"{sanitized}{ErrorSuffix}";
    }

    private static string GetAttributeString(ReadOnlyTagHelperAttributeList attributes, string attributeName) =>
        attributes.TryGetAttribute(attributeName, out TagHelperAttribute? attribute)
            ? GetAttributeString(attribute)
            : string.Empty;

    private static string? GetTrimmedAttributeString(ReadOnlyTagHelperAttributeList attributes, string attributeName) =>
        attributes.TryGetAttribute(attributeName, out TagHelperAttribute? attribute)
            ? GetAttributeString(attribute).Trim()
            : null;

    private static string GetAttributeString(TagHelperAttribute attribute)
    {
        if (attribute.Value is null)
            return string.Empty;

        if (attribute.Value is string str)
            return str;

        if (attribute.Value is IHtmlContent htmlContent)
        {
            using var writer = new StringWriter();
            htmlContent.WriteTo(writer, HtmlEncoder.Default);
            return writer.ToString();
        }

        return attribute.Value.ToString() ?? string.Empty;
    }
}
