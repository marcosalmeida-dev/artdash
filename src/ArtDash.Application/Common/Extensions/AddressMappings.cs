namespace ArtDash.Application.Common.Extensions;

public static class AddressMappings
{
    public static AddressDto ToDto(this Address address) => new()
    {
        ZipCode = address.ZipCode,
        Street = address.Street,
        Number = address.Number,
        Complement = address.Complement,
        District = address.District,
        City = address.City,
        State = address.State,
        Latitude = address.Latitude,
        Longitude = address.Longitude,
        Accuracy = address.HasCoordinates ? address.Accuracy : null
    };

    /// <summary>
    /// Coordinates are kept only when both are present and real (not 0,0 nor out of range): a broken pin is
    /// worse than none, since it hides the address from the geocoding that would fix it.
    /// </summary>
    public static Address ToDomain(this AddressDto dto)
    {
        var address = ToDomainWithoutLocation(dto);
        if (GeoPoint.From(dto.Latitude, dto.Longitude) is { } point)
        {
            address.Latitude = Math.Round(point.Latitude, 6);
            address.Longitude = Math.Round(point.Longitude, 6);
            address.Accuracy = dto.Accuracy;
        }

        return address;
    }

    private static Address ToDomainWithoutLocation(AddressDto dto) => new()
    {
        ZipCode = Address.NormalizeZipCode(dto.ZipCode),
        Street = dto.Street.Trim(),
        Number = dto.Number.Trim(),
        Complement = dto.Complement.NullIfWhiteSpace(),
        District = dto.District.Trim(),
        City = dto.City.Trim(),
        State = dto.State.Trim().ToUpperInvariant()
    };
}
