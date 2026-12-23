using System.Reflection;
using CoopMarket.Data;
using CoopMarket.Services.AuditLogs;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Admin.UnitTests.AuditLogs;

/// <summary>
///     TASK-04 architecture/inventory test: every mutating <c>OnPost*</c> handler under
///     <c>Pages/Admin</c> must delegate to a service method, and no PageModel may write audit
///     entries itself (services own audit events because they own the outcome and invariant).
///     This is a maintained allow-list, not a fully automatic call-graph check: adding a new
///     <c>OnPost*</c> handler that isn't in <see cref="ExpectedMutatingHandlers" /> fails this test,
///     forcing the author to confirm the delegated service method is audited (per the per-service
///     coverage tests in this project) before adding it to the list.
/// </summary>
public class PageModelAuditCoverageTests
{
    /// <summary>
    ///     (PageModel full type name, OnPost handler name) pairs confirmed to delegate to an
    ///     audited service method. Derived directly from Pages/Admin as of this task.
    /// </summary>
    private static readonly HashSet<(string TypeFullName, string Handler)> ExpectedMutatingHandlers = new()
    {
        ("CoopMarket.Pages.Admin.Users.IndexModel", "OnPostUnlockAsync"),
        ("CoopMarket.Pages.Admin.Users.DetailsModel", "OnPostUnlockAsync"),
        ("CoopMarket.Pages.Admin.Users.DetailsModel", "OnPostResetTwoFactorAsync"),
        ("CoopMarket.Pages.Admin.Users.DetailsModel", "OnPostAddRoleAsync"),
        ("CoopMarket.Pages.Admin.Users.DetailsModel", "OnPostRemoveRoleAsync"),
        ("CoopMarket.Pages.Admin.Users.DetailsModel", "OnPostAddClaimAsync"),
        ("CoopMarket.Pages.Admin.Users.DetailsModel", "OnPostRemoveClaimAsync"),
        ("CoopMarket.Pages.Admin.Users.DetailsModel", "OnPostRevokeUserAccessAsync"),
        ("CoopMarket.Pages.Admin.Users.DetailsModel", "OnPostSuspendAsync"),
        ("CoopMarket.Pages.Admin.Users.DetailsModel", "OnPostDeleteAsync"),
        ("CoopMarket.Pages.Admin.Users.CreateModel", "OnPostAsync"),
        ("CoopMarket.Pages.Admin.Users.ResetPasswordModel", "OnPostAsync"),

        ("CoopMarket.Pages.Admin.Roles.CreateModel", "OnPostAsync"),
        ("CoopMarket.Pages.Admin.Roles.IndexModel", "OnPostDeleteAsync"),

        ("CoopMarket.Pages.Admin.Grants.IndexModel", "OnPostRevokeAsync"),

        ("CoopMarket.Pages.Admin.Clients.BasicsModel", "OnPostAsync"),
        ("CoopMarket.Pages.Admin.Clients.DetailsModel", "OnPostToggleStatusAsync"),
        ("CoopMarket.Pages.Admin.Clients.DetailsModel", "OnPostDeleteAsync"),
        ("CoopMarket.Pages.Admin.Clients.PermissionsModel", "OnPostAsync"),
        ("CoopMarket.Pages.Admin.Clients.TokenSettingsModel", "OnPostAsync"),
        ("CoopMarket.Pages.Admin.Clients.AuthenticationModel", "OnPostAsync"),
        ("CoopMarket.Pages.Admin.Clients.SecretsModel", "OnPostGenerateAsync"),
        ("CoopMarket.Pages.Admin.Clients.SecretsModel", "OnPostRevokeAsync"),
        ("CoopMarket.Pages.Admin.Clients.CreateModel", "OnPostAsync"),
        ("CoopMarket.Pages.Admin.Clients.CloneModel", "OnPostAsync"),

        ("CoopMarket.Pages.Admin.ApiScopes.EditModel", "OnPostSaveAsync"),
        ("CoopMarket.Pages.Admin.ApiScopes.EditModel", "OnPostAddClaimAsync"),
        ("CoopMarket.Pages.Admin.ApiScopes.EditModel", "OnPostRemoveClaimAsync"),
        ("CoopMarket.Pages.Admin.ApiScopes.CreateModel", "OnPostAsync"),
        ("CoopMarket.Pages.Admin.ApiScopes.IndexModel", "OnPostDeleteAsync"),

        ("CoopMarket.Pages.Admin.IdentityResources.EditModel", "OnPostSaveAsync"),
        ("CoopMarket.Pages.Admin.IdentityResources.EditModel", "OnPostAddClaimAsync"),
        ("CoopMarket.Pages.Admin.IdentityResources.EditModel", "OnPostRemoveClaimAsync"),
        ("CoopMarket.Pages.Admin.IdentityResources.CreateModel", "OnPostAsync"),
        ("CoopMarket.Pages.Admin.IdentityResources.IndexModel", "OnPostDeleteAsync"),

        ("CoopMarket.Pages.Admin.Apis.EditorModel", "OnPostSaveBasicsAsync"),
        ("CoopMarket.Pages.Admin.Apis.EditorModel", "OnPostAddSecretAsync"),
        ("CoopMarket.Pages.Admin.Apis.EditorModel", "OnPostRevokeSecretAsync"),
        ("CoopMarket.Pages.Admin.Apis.EditorModel", "OnPostAttachScopeAsync"),
        ("CoopMarket.Pages.Admin.Apis.EditorModel", "OnPostCreateScopeAsync"),
        ("CoopMarket.Pages.Admin.Apis.EditorModel", "OnPostDetachScopeAsync"),
        ("CoopMarket.Pages.Admin.Apis.EditorModel", "OnPostAddClaimAsync"),
        ("CoopMarket.Pages.Admin.Apis.EditorModel", "OnPostRemoveClaimAsync"),
        ("CoopMarket.Pages.Admin.Apis.EditorModel", "OnPostEnableAsync"),
        ("CoopMarket.Pages.Admin.Apis.EditorModel", "OnPostDisableAsync"),
        ("CoopMarket.Pages.Admin.Apis.EditorModel", "OnPostDeleteAsync")
    };

    /// <summary>
    ///     PageModels with zero OnPost* handlers today (pure read/filter pages). Listed explicitly
    ///     so their absence from <see cref="ExpectedMutatingHandlers" /> reads as intentional.
    /// </summary>
    private static readonly HashSet<string> KnownNonMutatingPageModels = new()
    {
        "CoopMarket.Pages.Admin.IndexModel",
        "CoopMarket.Pages.Admin.Keys.IndexModel",
        "CoopMarket.Pages.Admin.Clients.IndexModel",
        "CoopMarket.Pages.Admin.Apis.IndexModel",
        "CoopMarket.Pages.Admin.AuditLogs.IndexModel",
        "CoopMarket.Pages.Admin.Diagnostics.IndexModel"
    };

    private static IEnumerable<Type> GetAdminPageModelTypes()
    {
        return typeof(ApplicationDbContext).Assembly.GetTypes()
            .Where(t => t.IsClass && !t.IsAbstract)
            .Where(t => typeof(PageModel).IsAssignableFrom(t))
            .Where(t => t.Namespace != null &&
                        t.Namespace.StartsWith("CoopMarket.Pages.Admin", StringComparison.Ordinal));
    }

    private static IEnumerable<MethodInfo> GetOnPostHandlers(Type pageModelType)
    {
        return pageModelType.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.Name.StartsWith("OnPost", StringComparison.Ordinal));
    }

    [Fact]
    public void Should_BeOnTheAuditedAllowList_When_EveryOnPostHandlerUnderPagesAdmin()
    {
        var actualHandlers = GetAdminPageModelTypes()
            .SelectMany(t => GetOnPostHandlers(t).Select(m => (TypeFullName: t.FullName!, Handler: m.Name)))
            .ToHashSet();

        var missingFromAllowList = actualHandlers.Except(ExpectedMutatingHandlers).ToList();
        Assert.True(missingFromAllowList.Count == 0,
            "Found OnPost* handler(s) not on the audited allow-list (add them to ExpectedMutatingHandlers " +
            "only after confirming the delegated service method audits Succeeded/Denied/Failed outcomes): " +
            string.Join(", ", missingFromAllowList.Select(h => $"{h.TypeFullName}.{h.Handler}")));

        var removedFromCode = ExpectedMutatingHandlers.Except(actualHandlers).ToList();
        Assert.True(removedFromCode.Count == 0,
            "Allow-listed handler(s) no longer exist in the codebase - remove them from ExpectedMutatingHandlers: " +
            string.Join(", ", removedFromCode.Select(h => $"{h.TypeFullName}.{h.Handler}")));
    }

    [Fact]
    public void Should_AvoidDirectAuditWriterDependencies_When_InspectingAdminPageModels()
    {
        // PageModels must not audit directly - only services own audit events, since only
        // services know the outcome and invariant behind a mutation.
        var offenders = GetAdminPageModelTypes()
            .Where(t => t.GetConstructors()
                .SelectMany(c => c.GetParameters())
                .Any(p => p.ParameterType == typeof(IAuditWriter)))
            .Select(t => t.FullName)
            .ToList();

        Assert.True(offenders.Count == 0,
            "PageModel(s) inject IAuditWriter directly - auditing belongs in the service layer: " +
            string.Join(", ", offenders));
    }

    [Fact]
    public void Should_StillHaveNoOnPostHandlers_When_KnownNonMutatingPageModels()
    {
        var readOnlyModels = GetAdminPageModelTypes().Where(type => !GetOnPostHandlers(type).Any())
            .Select(type => type.FullName!).ToHashSet(StringComparer.Ordinal);
        Assert.Empty(readOnlyModels.Except(KnownNonMutatingPageModels));

        foreach (string typeName in KnownNonMutatingPageModels)
        {
            Type? type = GetAdminPageModelTypes().SingleOrDefault(t => t.FullName == typeName);
            Assert.True(type != null,
                $"Expected PageModel '{typeName}' was not found - update KnownNonMutatingPageModels.");

            var handlers = GetOnPostHandlers(type!).ToList();
            Assert.True(handlers.Count == 0,
                $"'{typeName}' was documented as non-mutating but now has OnPost handler(s): {string.Join(", ", handlers.Select(m => m.Name))}. " +
                "Move it into ExpectedMutatingHandlers once its delegated service method is confirmed audited.");
        }
    }
}