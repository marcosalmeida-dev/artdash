using ArtDash.Shared.Documents;

namespace ArtDash.Application.Tests;

public sealed class StateRegistrationTests
{
    // Examples from the Sintegra check-digit rules of each state.
    [Theory]
    [InlineData("AC", "01.004.823/001-12")]
    [InlineData("AL", "240000048")]
    [InlineData("AP", "030123459")]
    [InlineData("BA", "123456-63")]
    [InlineData("BA", "612345-57")]
    [InlineData("BA", "1000003-06")]
    [InlineData("CE", "06000001-5")]
    [InlineData("DF", "07300001001-09")]
    [InlineData("GO", "10.987.654-7")]
    [InlineData("MA", "120000385")]
    [InlineData("MT", "0013000001-9")]
    [InlineData("MG", "062.307.904/0081")]
    [InlineData("PA", "15-999999-5")]
    [InlineData("PB", "06000001-5")]
    [InlineData("PR", "123.45678-50")]
    [InlineData("PE", "0321418-40")]
    [InlineData("PE", "18.1.001.0000004-9")]
    [InlineData("PI", "012345679")]
    [InlineData("RJ", "99.999.99-3")]
    [InlineData("RN", "20.040.040-1")]
    [InlineData("RN", "20.0.040.040-0")]
    [InlineData("RS", "224/3658792")]
    [InlineData("RO", "0000000062521-3")]
    [InlineData("RO", "101.62521-3")]
    [InlineData("RR", "24006628-1")]
    [InlineData("SC", "251.040.852")]
    [InlineData("SP", "110.042.490.114")]
    [InlineData("SE", "27123456-3")]
    [InlineData("TO", "29.01.022783-6")]
    [InlineData("sp", "110042490114")]
    public void Valid_state_registrations_are_accepted(string state, string value) =>
        StateRegistration.IsValid(value, state).ShouldBeTrue();

    [Theory]
    [InlineData("SP", "110.042.490.115")] // wrong check digit
    [InlineData("SP", "110.042.491.114")] // wrong first check digit
    [InlineData("SC", "251.040.853")]
    [InlineData("MG", "062.307.904/0082")]
    [InlineData("BA", "123456-64")]
    [InlineData("SC", "25104085")] // too short
    [InlineData("RJ", "251.040.852")] // valid in SC, not in RJ
    [InlineData("XX", "251.040.852")] // unknown state
    [InlineData(null, "251.040.852")] // no state
    [InlineData("SC", "ABC123")]
    public void Invalid_state_registrations_are_rejected(string? state, string value) =>
        StateRegistration.IsValid(value, state).ShouldBeFalse();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ISENTO")]
    [InlineData(" isento ")]
    public void Blank_or_exempt_is_accepted_in_any_state(string? value) =>
        StateRegistration.IsValid(value, "SC").ShouldBeTrue();

    [Theory]
    [InlineData("110.042.490.114", "110042490114")]
    [InlineData("isento", "ISENTO")]
    [InlineData("  ", null)]
    public void Normalize_keeps_digits_or_exempt(string value, string? expected) =>
        StateRegistration.Normalize(value).ShouldBe(expected);

    [Theory]
    [InlineData("110042490114", "SP", "110.042.490.114")]
    [InlineData("0623079040081", "MG", "062.307.904/0081")]
    [InlineData("12345663", "BA", "12345663")]
    [InlineData("ISENTO", "SC", "ISENTO")]
    [InlineData("110042490114", "SC", "110042490114")] // longer than the SC mask
    [InlineData(null, "SC", "")]
    public void Format_applies_the_state_mask(string? value, string state, string expected) =>
        StateRegistration.Format(value, state).ShouldBe(expected);

    [Fact]
    public void Each_state_has_its_mask()
    {
        StateRegistration.MaskFor("SP").ShouldBe("000.000.000.000");
        StateRegistration.MaskFor("mg").ShouldBe("000.000.000/0000");
        StateRegistration.MaskFor(null).ShouldBe(StateRegistration.DefaultMask);
    }
}
