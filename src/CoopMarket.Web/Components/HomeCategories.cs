using CoopMarket.Web.Services;

namespace CoopMarket.Web.Components;

public sealed record HomeCategories(
    DashboardCategoryDto[] Categories, DashboardCategoryDto[]? Frequent, CategoryBranchDto[]? Branches);
