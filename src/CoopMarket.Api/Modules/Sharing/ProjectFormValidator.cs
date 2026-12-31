using CoopMarket.Api.Modules.Sharing.Data;
using CoopMarket.Api.Pagination;
using CoopMarket.Api.Places;
using CoopMarket.Api.Validation;

namespace CoopMarket.Api.Modules.Sharing;

internal sealed record NearbyProjectsQuery(string? Place, int RadiusKm, bool? OpenOnly, int? Page);

internal sealed record ProjectRequest(
    string? Title, string? Description, string? ProjectDate, string? Place, int? VolunteersNeeded);

internal sealed record CheckedProjectForm(
    string Title, string Description, DateOnly ProjectDate, Area Area, int VolunteersNeeded)
{
    public CommunityProject ToProject(Guid id, Guid organiserId, DateTimeOffset publishedAtUtc) =>
        new()
        {
            Id = id,
            OrganiserId = organiserId,
            Title = Title,
            Description = Description,
            ProjectDate = ProjectDate,
            Area = Area,
            VolunteersNeeded = VolunteersNeeded,
            PublishedAtUtc = publishedAtUtc
        };
}

internal static class ProjectFormValidator
{
    public static (Area? Centre, Dictionary<string, string[]> Errors) CheckNearby(
        NearbyProjectsQuery query, PlaceDirectory places)
    {
        Area? centre = places.Find(query.Place);
        var errors = new Dictionary<string, string[]>();
        if (centre is null)
            errors["place"] = [PlacesEndpoints.Unknown];
        if (query.RadiusKm is < 1 or > SharingEndpoints.MaxRadiusKm)
            errors["radiusKm"] = [$"Choose a distance of 1 to {SharingEndpoints.MaxRadiusKm} km."];
        PageNumberValidation.AddErrorIfInvalid(query.Page, errors);
        return (centre, errors);
    }

    public static (CheckedProjectForm? Details, Dictionary<string, string[]> Errors) Check(
        ProjectRequest request, DateOnly today, PlaceDirectory places)
    {
        var errors = new Dictionary<string, string[]>();
        string title = request.Title?.Trim() ?? "";
        string description = request.Description?.Trim() ?? "";
        Area? area = places.Find(request.Place);

        if (title.Length is 0 or > CommunityProject.TitleMaxLength)
            errors["title"] = [$"Enter a title of up to {CommunityProject.TitleMaxLength} characters."];
        if (description.Length is 0 or > CommunityProject.DescriptionMaxLength)
            errors["description"] = [$"Enter a description of up to {CommunityProject.DescriptionMaxLength} characters."];
        if (area is null)
            errors["place"] = [PlacesEndpoints.Unknown];

        bool validDate = DateRangeParser.TryParseWithinOneYear(request.ProjectDate, today, out DateOnly projectDate);
        if (!validDate)
            errors["projectDate"] = [DateRangeParser.WithinOneYearError];

        if (request.VolunteersNeeded is not (>= CommunityProject.MinVolunteersNeeded and <= CommunityProject.MaxVolunteersNeeded))
            errors["volunteersNeeded"] = [$"Choose from {CommunityProject.MinVolunteersNeeded} to {CommunityProject.MaxVolunteersNeeded} volunteers."];

        return errors.Count > 0
            ? (null, errors)
            : (new CheckedProjectForm(title, description, projectDate, area!, request.VolunteersNeeded!.Value), errors);
    }
}
