using FraudAlert.Domain.Transactions;
using FraudAlert.Simulator;

namespace FraudAlert.UnitTests;

public class IbanTests
{
    // Published examples from the IBAN registry, not real accounts.
    [Theory]
    [InlineData("TR330006100519786457841326")]
    [InlineData("tr33 0006 1005 1978 6457 8413 26")]
    [InlineData("DE89370400440532013000")]
    [InlineData("GB82WEST12345698765432")]
    public void Accepts_valid_ibans(string value) => Assert.True(Iban.TryParse(value, out _));

    [Theory]
    [InlineData("TR330006100519786457841327")] // wrong checksum
    [InlineData("TR33000610051978645784132")]  // too short
    [InlineData("0033000610051978645784132")]
    [InlineData("TR33-0006-1005-1978-6457-8413-26")]
    [InlineData("")]
    [InlineData(null)]
    public void Rejects_everything_else(string? value) => Assert.False(Iban.TryParse(value, out _));

    [Fact]
    public void Printing_an_iban_never_reveals_it()
    {
        Assert.True(Iban.TryParse("TR330006100519786457841326", out var iban));
        Assert.Equal("TR** **** 1326", $"{iban}");
    }

    [Fact]
    public void Simulator_ibans_are_well_formed()
    {
        var events = new SyntheticBank(7, customers: 20, days: 10, Given.Now).Generate();
        Assert.All(events.Where(e => e.Iban is not null), e => Assert.True(Iban.TryParse(e.Iban, out _), e.Iban));
    }
}
