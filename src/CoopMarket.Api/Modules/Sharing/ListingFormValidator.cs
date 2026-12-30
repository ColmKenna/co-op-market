using CoopMarket.Api.Modules.Sharing.Data;
using CoopMarket.Api.Pagination;
using CoopMarket.Api.Photos;
using CoopMarket.Api.Places;
using CoopMarket.Api.Validation;

namespace CoopMarket.Api.Modules.Sharing;

internal sealed record NearbyListingsQuery(string? Place, int RadiusKm, ListingKind? Kind, bool? AvailableOnly, int? Page);

internal static class ListingFormValidator
{
    public const string InvalidKind = "Choose Item, Produce or TimeOrSkills.";

    public static (Area? Centre, Dictionary<string, string[]> Errors) CheckNearby(
        NearbyListingsQuery query, PlaceDirectory places)
    {
        Area? centre = places.Find(query.Place);
        var errors = new Dictionary<string, string[]>();
        if (centre is null)
            errors["place"] = [PlacesEndpoints.Unknown];
        if (query.RadiusKm is < 1 or > SharingEndpoints.MaxRadiusKm)
            errors["radiusKm"] = [$"Choose a distance of 1 to {SharingEndpoints.MaxRadiusKm} km."];
        if (query.Kind is { } wanted && !Enum.IsDefined(wanted))
            errors["kind"] = [InvalidKind];
        PageNumberValidation.AddErrorIfInvalid(query.Page, errors);
        return (centre, errors);
    }

    /// <summary>Checks what a member typed, and cleans the photos once everything else is right.</summary>
    public static async Task<(CheckedForm? Details, Dictionary<string, string[]> Errors)> CheckAsync(
        ListingForm form, ListingKind kind, int keptPhotos, DateOnly today, PlaceDirectory places, PhotoCleaner cleaner,
        CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        (string title, string description, Area? area) = CheckCoreFields(form, places, errors);
        (string? quantity, DateOnly? useBy) = kind == ListingKind.Produce
            ? CheckProduceFields(form, today, errors)
            : (null, null);
        bool offersHelp = kind == ListingKind.TimeOrSkills;
        string? availability = offersHelp ? form.AvailabilityDescription?.Trim() : null;
        if (offersHelp && (string.IsNullOrEmpty(availability) || availability.Length > Listing.AvailabilityDescriptionMaxLength))
            errors["availabilityDescription"] = [$"Say when you can help, in up to {Listing.AvailabilityDescriptionMaxLength} characters."];

        CheckPhotos(form.Photos, keptPhotos, offersHelp, errors);
        if (errors.Count > 0)
            return (null, errors);

        IReadOnlyList<byte[]>? photos = await CleanPhotosAsync(form.Photos, cleaner, errors, cancellationToken);
        return photos is null
            ? (null, errors)
            : (new CheckedForm(title, description, quantity, useBy, availability, area!, photos), errors);
    }

    private static (string Title, string Description, Area? Area) CheckCoreFields(
        ListingForm form, PlaceDirectory places, Dictionary<string, string[]> errors)
    {
        string title = form.Title?.Trim() ?? "", description = form.Description?.Trim() ?? "";
        Area? area = places.Find(form.Place);
        if (title.Length is 0 or > Listing.TitleMaxLength)
            errors["title"] = [$"Enter a title of up to {Listing.TitleMaxLength} characters."];
        if (description.Length is 0 or > Listing.DescriptionMaxLength)
            errors["description"] = [$"Enter a description of up to {Listing.DescriptionMaxLength} characters."];
        if (area is null)
            errors["place"] = [PlacesEndpoints.Unknown];
        return (title, description, area);
    }

    private static (string Quantity, DateOnly? UseBy) CheckProduceFields(
        ListingForm form, DateOnly today, Dictionary<string, string[]> errors)
    {
        string quantity = form.Quantity?.Trim() ?? "";
        if (quantity.Length is 0 or > Listing.QuantityMaxLength)
            errors["quantity"] = [$"Say how much there is, in up to {Listing.QuantityMaxLength} characters."];

        if (DateRangeParser.TryParseWithinOneYear(form.UseBy, today, out DateOnly useBy))
            return (quantity, useBy);

        errors["useBy"] = [DateRangeParser.WithinOneYearError];
        return (quantity, null);
    }

    private static void CheckPhotos(IFormFileCollection photos, int keptPhotos, bool optional, Dictionary<string, string[]> errors)
    {
        int count = keptPhotos + photos.Count;
        if ((!optional && count == 0) || count > Listing.MaxPhotos)
            errors["photos"] = [optional ? $"Have up to {Listing.MaxPhotos} photos." : $"Have 1 to {Listing.MaxPhotos} photos."];
        else if (photos.Any(photo => photo.Length > PhotoCleaner.MaxUploadBytes))
            errors["photos"] = [$"Each photo can be up to {PhotoCleaner.MaxUploadBytes / 1024 / 1024} MB."];
    }

    private static async Task<IReadOnlyList<byte[]>?> CleanPhotosAsync(
        IFormFileCollection photos, PhotoCleaner cleaner, Dictionary<string, string[]> errors, CancellationToken cancellationToken)
    {
        if (await cleaner.CleanAsync(photos, cancellationToken) is { } cleaned)
            return cleaned;

        errors["photos"] = [PhotoCleaner.NotAPhoto];
        return null;
    }
}
