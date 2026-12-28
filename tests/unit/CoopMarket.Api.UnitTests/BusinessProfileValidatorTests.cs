using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Places;

namespace CoopMarket.Api.UnitTests;

public sealed class BusinessProfileValidatorTests
{
    private static readonly PlaceDirectory Places = new();

    [Fact]
    public void Should_NormalizeAndTrimValidFields_When_InputIsValid()
    {
        BusinessProfileInput input = CreateInput(
            name: "  Harbour Bakery  ",
            contactEmail: "  hello@harbourbakery.ie  ",
            isNotVatRegistered: false,
            vatNumber: "  ie 1234567-t  ",
            addressLine1: "  12 Main Street  ",
            addressLine2: "  Unit 4  ",
            place: "  cork  ",
            postcode: "  t12 ab34  ",
            phone: "  +353 21 123 4567  ");

        Dictionary<string, string[]> errors = BusinessProfileValidator.Validate(input, Places, out NormalizedBusiness normalized);

        Assert.Empty(errors);
        Assert.Equal("Harbour Bakery", normalized.Name);
        Assert.Equal("hello@harbourbakery.ie", normalized.ContactEmail);
        Assert.False(normalized.IsNotVatRegistered);
        Assert.Equal("IE1234567T", normalized.VatNumber);
        Assert.Equal("12 Main Street", normalized.AddressLine1);
        Assert.Equal("Unit 4", normalized.AddressLine2);
        Assert.Equal("Cork", normalized.Place);
        Assert.Equal("T12 AB34", normalized.Postcode);
        Assert.Equal("+353 21 123 4567", normalized.Phone);
    }

    [Fact]
    public void Should_NormalizeBlankOptionalFieldsToNullAndBlankRequiredStringsToEmpty_When_DraftIsBlank()
    {
        var input = new BusinessProfileInput(
            Name: "   ",
            ContactEmail: "   ",
            IsNotVatRegistered: false,
            VatNumber: "   ",
            AddressLine1: null,
            AddressLine2: "   ",
            Place: "   ",
            Postcode: "   ",
            Phone: "   ");

        Dictionary<string, string[]> errors = BusinessProfileValidator.Validate(input, Places, out NormalizedBusiness normalized);

        Assert.Empty(errors);
        Assert.Equal("", normalized.Name);
        Assert.Equal("", normalized.ContactEmail);
        Assert.False(normalized.IsNotVatRegistered);
        Assert.Null(normalized.VatNumber);
        Assert.Equal("", normalized.AddressLine1);
        Assert.Null(normalized.AddressLine2);
        Assert.Equal("", normalized.Place);
        Assert.Null(normalized.Postcode);
        Assert.Null(normalized.Phone);
    }

    [Fact]
    public void Should_AcceptNameAtMaxLengthAndRejectOverMaxLength()
    {
        BusinessProfileInput atLimit = CreateInput(name: new string('a', Business.NameMaxLength));
        BusinessProfileInput overLimit = CreateInput(name: new string('a', Business.NameMaxLength + 1));

        Dictionary<string, string[]> validErrors = BusinessProfileValidator.Validate(atLimit, Places, out NormalizedBusiness validNormalized);
        Dictionary<string, string[]> invalidErrors = BusinessProfileValidator.Validate(overLimit, Places, out _);

        Assert.Empty(validErrors);
        Assert.Equal(Business.NameMaxLength, validNormalized.Name.Length);
        Assert.Equal([$"Enter a business name of up to {Business.NameMaxLength} characters."], invalidErrors["name"]);
    }

    [Fact]
    public void Should_AcceptEmailAtMaxLengthAndRejectOverMaxLength()
    {
        const string domain = "@example.ie";
        string maxEmail = new string('a', Business.ContactEmailMaxLength - domain.Length) + domain;
        string tooLongEmail = new string('a', Business.ContactEmailMaxLength - domain.Length + 1) + domain;

        Dictionary<string, string[]> validErrors = BusinessProfileValidator.Validate(CreateInput(contactEmail: maxEmail), Places, out NormalizedBusiness validNormalized);
        Dictionary<string, string[]> invalidErrors = BusinessProfileValidator.Validate(CreateInput(contactEmail: tooLongEmail), Places, out _);

        Assert.Empty(validErrors);
        Assert.Equal(maxEmail, validNormalized.ContactEmail);
        Assert.Equal([$"Enter an email address of up to {Business.ContactEmailMaxLength} characters."], invalidErrors["contactEmail"]);
    }

    [Theory]
    [InlineData("not-an-email")]
    [InlineData("user@localhost")]
    [InlineData("user name@example.ie")]
    [InlineData("Display Name <user@example.ie>")]
    public void Should_ReturnContactEmailError_When_EmailIsInvalid(string email)
    {
        Dictionary<string, string[]> errors = BusinessProfileValidator.Validate(CreateInput(contactEmail: email), Places, out _);

        Assert.Equal(["Enter a valid email address."], errors["contactEmail"]);
    }

    [Fact]
    public void Should_ReturnVatError_When_NotVatRegisteredAndVatNumberIsProvided()
    {
        BusinessProfileInput input = CreateInput(isNotVatRegistered: true, vatNumber: "IE1234567T");

        Dictionary<string, string[]> errors = BusinessProfileValidator.Validate(input, Places, out NormalizedBusiness normalized);

        Assert.Equal(["Clear the VAT number if you aren't registered for VAT."], errors["vatNumber"]);
        Assert.True(normalized.IsNotVatRegistered);
        Assert.Null(normalized.VatNumber);
    }

    [Fact]
    public void Should_AcceptNotVatRegistered_When_VatNumberIsBlank()
    {
        BusinessProfileInput input = CreateInput(isNotVatRegistered: true, vatNumber: "   ");

        Dictionary<string, string[]> errors = BusinessProfileValidator.Validate(input, Places, out NormalizedBusiness normalized);

        Assert.Empty(errors);
        Assert.True(normalized.IsNotVatRegistered);
        Assert.Null(normalized.VatNumber);
    }

    [Fact]
    public void Should_ReturnVatError_When_VatNumberIsInvalid()
    {
        BusinessProfileInput input = CreateInput(isNotVatRegistered: false, vatNumber: "FR12345678901");

        Dictionary<string, string[]> errors = BusinessProfileValidator.Validate(input, Places, out NormalizedBusiness normalized);

        Assert.Equal(
            ["Enter a valid Irish (IE) or Northern Ireland/UK (XI or GB) VAT number, or tick that you aren't registered for VAT."],
            errors["vatNumber"]);
        Assert.Null(normalized.VatNumber);
    }

    [Fact]
    public void Should_AcceptAddressLinesAtMaxLengthAndRejectOverMaxLength()
    {
        string atLimit = new string('x', Business.AddressLineMaxLength);
        string overLimit = new string('x', Business.AddressLineMaxLength + 1);

        Dictionary<string, string[]> validErrors = BusinessProfileValidator.Validate(
            CreateInput(addressLine1: atLimit, addressLine2: atLimit), Places, out _);
        Dictionary<string, string[]> invalidErrors = BusinessProfileValidator.Validate(
            CreateInput(addressLine1: overLimit, addressLine2: overLimit), Places, out _);

        Assert.Empty(validErrors);
        Assert.Equal([$"Enter an address line of up to {Business.AddressLineMaxLength} characters."], invalidErrors["addressLine1"]);
        Assert.Equal([$"Enter an address line of up to {Business.AddressLineMaxLength} characters."], invalidErrors["addressLine2"]);
    }

    [Fact]
    public void Should_ReturnPlaceError_When_PlaceIsUnknown()
    {
        Dictionary<string, string[]> errors = BusinessProfileValidator.Validate(CreateInput(place: "Atlantis"), Places, out NormalizedBusiness normalized);

        Assert.Equal([PlacesEndpoints.Unknown], errors["place"]);
        Assert.Equal("", normalized.Place);
    }

    [Fact]
    public void Should_AcceptPostcodeAtMaxLengthAndRejectOverMaxLength()
    {
        string atLimit = new string('a', Business.PostcodeMaxLength);
        string overLimit = new string('a', Business.PostcodeMaxLength + 1);

        Dictionary<string, string[]> validErrors = BusinessProfileValidator.Validate(
            CreateInput(postcode: atLimit), Places, out NormalizedBusiness validNormalized);
        Dictionary<string, string[]> invalidErrors = BusinessProfileValidator.Validate(
            CreateInput(postcode: overLimit), Places, out _);

        Assert.Empty(validErrors);
        Assert.Equal(atLimit.ToUpperInvariant(), validNormalized.Postcode);
        Assert.Equal([$"Enter a postcode of up to {Business.PostcodeMaxLength} characters."], invalidErrors["postcode"]);
    }

    [Theory]
    [InlineData("123")]
    [InlineData("021-abc-4567")]
    [InlineData("021 +123 4567")]
    public void Should_ReturnPhoneError_When_PhoneIsInvalid(string phone)
    {
        Dictionary<string, string[]> errors = BusinessProfileValidator.Validate(CreateInput(phone: phone), Places, out _);

        Assert.Equal([PhoneNumber.Error], errors["phone"]);
    }

    [Fact]
    public void Should_ReturnEmptyChangeList_When_BusinessMatchesNormalizedValues()
    {
        Business existing = CreateBusiness();
        NormalizedBusiness next = ToNormalized(existing);

        List<string> changes = BusinessProfileValidator.DescribeChanges(existing, next);

        Assert.Empty(changes);
    }

    [Theory]
    [InlineData("name", "Name")]
    [InlineData("contactEmail", "Contact email")]
    [InlineData("isNotVatRegistered", "VAT registration")]
    [InlineData("vatNumber", "VAT number")]
    [InlineData("addressLine1", "Address line 1")]
    [InlineData("addressLine2", "Address line 2")]
    [InlineData("place", "Town or village")]
    [InlineData("postcode", "Postcode")]
    [InlineData("phone", "Phone number")]
    public void Should_DescribeSingleFieldChange_When_OneTrackedFieldDiffers(string field, string expectedLabel)
    {
        Business existing = CreateBusiness();
        NormalizedBusiness next = MutateField(ToNormalized(existing), field);

        List<string> changes = BusinessProfileValidator.DescribeChanges(existing, next);

        Assert.Equal([expectedLabel], changes);
    }

    [Fact]
    public void Should_DescribeAllChangedFieldsInOrder_When_MultipleFieldsChange()
    {
        Business existing = CreateBusiness();
        var next = new NormalizedBusiness(
            Name: "New Bakery",
            ContactEmail: "new@harbourbakery.ie",
            IsNotVatRegistered: true,
            VatNumber: null,
            AddressLine1: "99 Quay Street",
            AddressLine2: null,
            Place: "Galway",
            Postcode: "H91 XY12",
            Phone: "091 555 1234");

        List<string> changes = BusinessProfileValidator.DescribeChanges(existing, next);

        Assert.Equal(
            [
                "Name",
                "Contact email",
                "VAT registration",
                "VAT number",
                "Address line 1",
                "Address line 2",
                "Town or village",
                "Postcode",
                "Phone number"
            ],
            changes);
    }

    private static NormalizedBusiness MutateField(NormalizedBusiness next, string field) => field switch
    {
        "name" => next with { Name = "Updated Name" },
        "contactEmail" => next with { ContactEmail = "sales@harbourbakery.ie" },
        "isNotVatRegistered" => next with { IsNotVatRegistered = true },
        "vatNumber" => next with { VatNumber = "XI123456789" },
        "addressLine1" => next with { AddressLine1 = "22 Harbour Road" },
        "addressLine2" => next with { AddressLine2 = "Floor 2" },
        "place" => next with { Place = "Galway" },
        "postcode" => next with { Postcode = "T12 CD56" },
        "phone" => next with { Phone = "021 987 6543" },
        _ => throw new ArgumentOutOfRangeException(nameof(field), field, null)
    };

    private static BusinessProfileInput CreateInput(
        string? name = "Harbour Bakery",
        string? contactEmail = "hello@harbourbakery.ie",
        bool isNotVatRegistered = false,
        string? vatNumber = "IE1234567T",
        string? addressLine1 = "12 Main Street",
        string? addressLine2 = "Unit 4",
        string? place = "Cork",
        string? postcode = "T12 AB34",
        string? phone = "021 123 4567") =>
        new(name, contactEmail, isNotVatRegistered, vatNumber, addressLine1, addressLine2, place, postcode, phone);

    private static Business CreateBusiness()
    {
        var now = new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
        return new Business
        {
            Id = Guid.NewGuid(),
            OwnerMemberId = Guid.NewGuid(),
            Name = "Harbour Bakery",
            ContactEmail = "hello@harbourbakery.ie",
            IsNotVatRegistered = false,
            VatNumber = "IE1234567T",
            AddressLine1 = "12 Main Street",
            AddressLine2 = "Unit 4",
            Place = "Cork",
            Postcode = "T12 AB34",
            Phone = "021 123 4567",
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
    }

    private static NormalizedBusiness ToNormalized(Business business) =>
        new(
            business.Name,
            business.ContactEmail,
            business.IsNotVatRegistered,
            business.VatNumber,
            business.AddressLine1,
            business.AddressLine2,
            business.Place,
            business.Postcode,
            business.Phone);
}
