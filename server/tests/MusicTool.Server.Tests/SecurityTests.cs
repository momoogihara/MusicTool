using MusicTool.Server.Security;
using Xunit;

namespace MusicTool.Server.Tests;

public class TokensTests
{
    [Fact]
    public void A_token_is_43_URL_safe_characters_and_never_repeats()
    {
        var all = Enumerable.Range(0, 500).Select(_ => Tokens.New()).ToList();
        Assert.All(all, t => Assert.True(Tokens.LooksValid(t), t));
        Assert.Equal(500, all.Distinct().Count());
    }

    [Fact]
    public void The_hash_is_SHA256_so_SQL_can_check_it_too() =>
        Assert.Equal(Convert.FromHexString("BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD"), Tokens.Hash("abc"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("short")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa+")]   // 43 but "+" is not URL-safe
    public void Wrong_shapes_are_not_looked_up(string? t) => Assert.False(Tokens.LooksValid(t));
}

public class PinGuardTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("123")]
    [InlineData("123456789")]
    [InlineData("12ab")]
    public void A_pin_that_is_not_4_to_8_digits_counts_as_not_set(string? setting) =>
        Assert.Equal(PinResult.NotSet, new PinGuard(setting, TimeProvider.System).Check("d-000001", setting).Result);

    [Fact]
    public void Wrong_tries_are_counted()
    {
        var g = new PinGuard("2468", TimeProvider.System);
        Assert.Equal((PinResult.Wrong, 1), g.Check("d-000001", "0000"));
        Assert.Equal((PinResult.Wrong, 2), g.Check("d-000001", ""));
        Assert.Equal(PinResult.Ok, g.Check("d-000001", "2468").Result);   // right PIN → count back to 0
        Assert.Equal((PinResult.Wrong, 1), g.Check("d-000001", "2469"));
    }
}
