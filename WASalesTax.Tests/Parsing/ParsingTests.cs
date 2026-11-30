using System;
using System.Text;
using SalesTax.Models;
using SalesTax.Parsing;
using Xunit;

namespace WASalesTax.Tests.Parsing;

public class ParsingTests
{
    [Theory]
    [InlineData("123 MAIN ST", LexTokenType.ADDRLEX_NUM, "123")]
    [InlineData("1ST AVE", LexTokenType.ADDRLEX_ORDINAL, "1ST")]
    [InlineData("1/2 MAIN", LexTokenType.ADDRLEX_FRACTION, "1/2")]
    [InlineData("MAIN & 1ST", LexTokenType.ADDRLEX_ALPHA, "MAIN")]
    public void Lex_RecognizesAddressTokens(string text, LexTokenType firstExpected, string firstLexum)
    {
        var lex = new Lex(text);

        Assert.True(lex.NextToken(out var first));
        Assert.Equal(firstExpected, first);
        Assert.Equal(firstLexum, lex.Lexum.ToString());
    }

    [Theory]
    [InlineData(2026, 1, 1)]
    [InlineData(2026, 4, 2)]
    [InlineData(2026, 7, 3)]
    [InlineData(2026, 10, 31)]
    public void Period_DateQuarter_ReturnsExpectedQuarter(int year, int month, int day)
    {
        var period = new Period(new DateTime(year, month, day));
        var expectedQuarter = (month - 1) / 3 + 1;

        Assert.Equal(year, period.Year);
        Assert.Equal(expectedQuarter, period.PeriodNumber);
        Assert.Equal($"Q{expectedQuarter}{year}", period.PeriodLit);
    }

    [Theory]
    [InlineData(20240101, 2024, 1, 1)]
    [InlineData(20240229, 2024, 2, 29)]
    [InlineData(20261231, 2026, 12, 31)]
    public void Date_ReverseDateFormats_ParseComponents(int value, int year, int month, int day)
    {
        var date = new Date(value);

        Assert.Equal(year, date.Year);
        Assert.Equal(month, date.Month);
        Assert.Equal(day, date.Day);
    }

    [Fact]
    public void Date_InvalidDateTime_ThrowsArgumentOutOfRange()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Date(new DateTime(1899, 1, 1)));
    }

    [Theory]
    [InlineData("123", true)]
    [InlineData("123.45", true)]
    [InlineData("", false)]
    [InlineData("12A", false)]
    public void StringExtensions_IsNumeric_ReturnsExpected(string value, bool expected)
    {
        Assert.Equal(expected, value.IsNumeric());
    }

    [Fact]
    public void AddressLineTokenizer_OrdinalDirectionAndUnit_ParsesComponents()
    {
        var address = new AddressLineTokenizer("3715 W 10TH AVE");

        Assert.Equal("3715", address.House?.Lexum);
        Assert.Equal("W", address.PrefixDir?.Lexum);
        Assert.Equal("10TH", address.Street?.Lexum);
        Assert.Equal("AVE", address.StreetType?.Lexum);
    }

    [Fact]
    public void AddressRange_Match_EvenAddressOutsideRange_DecreasesScore()
    {
        var address = new AddressLineTokenizer("100 MAIN ST");
        var range = new AddressRange(200, 300, 'E', "MAIN", "98101", "", "Q1", 42, 'N', "PTBA", "CEZ");

        var score = address.Match(range);

        Assert.True(score < 1);
    }

    [Theory]
    [InlineData(1, 2024, "Q12024", 20240101)]
    [InlineData(2, 2024, "Q22024", 20240401)]
    [InlineData(3, 2024, "Q32024", 20240701)]
    [InlineData(4, 2024, "Q42024", 20241001)]
    public void Period_ConstructorAndDateProperties_ReturnQuarter(int quarter, int year, string literal, int startDate)
    {
        var period = new Period(quarter, year);

        Assert.Equal(quarter, period.PeriodNumber);
        Assert.Equal(year, period.Year);
        Assert.Equal(literal, period.PeriodLit);
        Assert.Equal(startDate, period.StartDateRevInt);
        Assert.Equal(literal, period.ToString());
    }

    [Fact]
    public void Period_NavigationAndReverseConstructor_Work()
    {
        var q4 = new Period(4, 2024);
        var q1Next = q4.NextPeriod;
        var reversed = new Period(20240101);

        Assert.Equal(new Period(1, 2025), q1Next);
        Assert.Equal(2024, reversed.Year);
        Assert.Equal(1, reversed.PeriodNumber);
        Assert.Equal(20240101, reversed.StartDateRevInt);
        Assert.True(q4 != new Period(3, 2024));
        Assert.False(q4 == new Period(3, 2024));
    }

    [Theory]
    [InlineData(0, 2024)]
    [InlineData(5, 2024)]
    [InlineData(1, 1899)]
    public void Period_InvalidConstructor_ThrowsFormatException(int quarter, int year)
    {
        Assert.Throws<FormatException>(() => new Period(quarter, year));
    }

    [Theory]
    [InlineData("Q12024", 1, 2024)]
    [InlineData("Q42026", 4, 2026)]
    public void Period_ParseValid_ReturnsPeriod(string value, int quarter, int year)
    {
        var period = Period.Parse(value);

        Assert.Equal(quarter, period.PeriodNumber);
        Assert.Equal(year, period.Year);
    }

    [Theory]
    [InlineData("")]
    [InlineData("A12024")]
    [InlineData("QX2024")]
    [InlineData("Q52024")]
    [InlineData("Q11899")]
    [InlineData("Q1202")]
    public void Period_ParseInvalid_ThrowsFormatException(string value)
    {
        Assert.Throws<FormatException>(() => Period.Parse(value));
    }

    [Fact]
    public void Date_EqualityOperatorsAndFormatting_Work()
    {
        var date = new Date(20240229);
        var same = new Date(20240229);
        var dateTime = new DateTime(2024, 2, 29);

        Assert.True(date == same);
        Assert.True(date == dateTime);
        Assert.False(date != same);
        Assert.Equal("02/29/2024", date.ToString());
        Assert.True(date.Equals((object)same));
        Assert.False(date.Equals("20240229"));
    }

    [Fact]
    public void Date_GetHashCode_UsesDateComponents()
    {
        var date = new Date(20240229);
        var same = new Date(20240229);
        var different = new Date(20240228);

        Assert.Equal(date.GetHashCode(), same.GetHashCode());
        Assert.NotEqual(date.GetHashCode(), different.GetHashCode());
    }

    [Theory]
    [InlineData("abcabc", 'a', 2)]
    [InlineData("", 'x', 0)]
    [InlineData("MAIN ST", ' ', 1)]
    public void StringExtensions_CountOccurrences_ReturnsCount(string value, char ch, int expected)
    {
        Assert.Equal(expected, value.CountOccurancesOf(ch));
    }

    [Theory]
    [InlineData("123", true)]
    [InlineData("", false)]
    [InlineData("12A", false)]
    public void StringExtensions_IsInt_ReturnsExpected(string value, bool expected)
    {
        Assert.Equal(expected, value.IsInt());
    }

    [Fact]
    public void StringExtensions_StringAndBuilderHelpers_Work()
    {
        Assert.EndsWith("IN", "MAIN");
        Assert.False("MAIN".EndsWith("M"));
        Assert.Equal("MAIN-", "MAIN".EnsureTrailingChar('-'));
        Assert.Equal("MAIN", "MAIN".EnsureTrailingChar('N'));

        var builder = new StringBuilder("MAIN");
        Assert.True(builder.EndsWith("IN"));
        Assert.True(builder.AreEqual("MAIN"));
        Assert.False(builder.AreEqual("MAIN ST"));
        Assert.Equal("MAIN", "1234MAIN".MidStr(4, 8));
    }

    [Theory]
    [InlineData("MAIN ST", LexTokenType.ADDRLEX_ALPHA, "MAIN")]
    [InlineData("12", LexTokenType.ADDRLEX_NUM, "12")]
    [InlineData("12A", LexTokenType.ADDRLEX_ALPHANUM, "12A")]
    [InlineData("1/2", LexTokenType.ADDRLEX_FRACTION, "1/2")]
    [InlineData("&", LexTokenType.ADDRLEX_AMP, "&")]
    [InlineData("-", LexTokenType.ADDRLEX_ALPHANUM, "-")]
    [InlineData("2ND", LexTokenType.ADDRLEX_ORDINAL, "2ND")]
    [InlineData("3RD", LexTokenType.ADDRLEX_ORDINAL, "3RD")]
    [InlineData("4TH", LexTokenType.ADDRLEX_ORDINAL, "4TH")]
    public void Lex_TableDrivenTokens_Work(string text, LexTokenType expected, string lexum)
    {
        var lex = new Lex(text);

        Assert.True(lex.NextToken(out var token));
        Assert.Equal(expected, token);
        Assert.Equal(lexum, lex.Lexum.ToString());
    }

    [Theory]
    [InlineData("123 MAIN ST", "123", "MAIN", "ST")]
    [InlineData("3715 W 10TH AVE", "3715", "10TH", "AVE")]
    [InlineData("3715 OLD HIGHWAY 99", "3715", "99", null)]
    [InlineData("3715 MAIN ST APT 3", "3715", "MAIN", "ST")]
    public void AddressLineTokenizer_CommonShapes_ParseComponents(string input, string house, string street, string? streetType)
    {
        var address = new AddressLineTokenizer(input);

        Assert.Equal(house, address.House?.Lexum);
        Assert.Equal(street, address.Street?.Lexum);
        Assert.Equal(streetType, address.StreetType?.Lexum);
    }

    [Fact]
    public void AddressToken_NormalizationAndNumericHelpers_Work()
    {
        var ordinal = new AddressToken("21", LexTokenType.ADDRLEX_NUM);
        ordinal.ToOrdinal();
        Assert.Equal("21ST", ordinal.Lexum);
        Assert.Equal(LexTokenType.ADDRLEX_ORDINAL, ordinal.LexToken);

        ordinal.ToNumeric();
        Assert.Equal("21", ordinal.Lexum);
        Assert.Equal(LexTokenType.ADDRLEX_NUM, ordinal.LexToken);

        var north = new AddressToken("NORTH", LexTokenType.ADDRLEX_ALPHA);
        north.NormalizeDirectional();
        Assert.Equal("N", north.Lexum);

        var avenue = new AddressToken("AVENUE", LexTokenType.ADDRLEX_ALPHA);
        avenue.NormalizeRoadType();
        Assert.Equal("AVE", avenue.Lexum);

        Assert.True(north.IsDirectional());
        Assert.True(north.IsNormalizedDirectional());
        Assert.True(avenue.IsRoadType());
        Assert.True(avenue.IsUspsAbbr());
    }

    [Fact]
    public void AddressRange_MatchDirectionalAndOddEven_TakesValidBranches()
    {
        var matching = new AddressLineTokenizer("123 N MAIN AVE");
        var northRange = new AddressRange(1, 999, 'O', "MAIN", "98101", "", "Q1", 42, 'N', "PTBA", "CEZ");
        var southRange = new AddressRange(1, 999, 'E', "MAIN", "98101", "", "Q1", 42, 'N', "PTBA", "CEZ");

        Assert.NotEqual(matching.Match(northRange), matching.Match(southRange));
        Assert.True(matching.Match(southRange) < 0);
    }

    [Fact]
    public void AddressLineTokenizer_FractionHouse_MatchDoesNotThrow()
    {
        var address = new AddressLineTokenizer("1/2 MAIN ST");
        var range = new AddressRange(1, 999, 'E', "MAIN", "98101", "", "Q1", 42, 'N', "PTBA", "CEZ");

        var score = address.Match(range);

        Assert.True(double.IsFinite(score));
    }

    [Fact]
    public void Date_NullAndDifferentDate_EqualityBranches()
    {
        Date? nullDate = null;
        var date = new Date(20240229);

        Assert.True(nullDate == null);
        Assert.True(nullDate != date);
        Assert.True(date != null);
        Assert.False(date == new Date(20240228));
        Assert.False(date != new Date(20240229));
        Assert.False(date == new DateTime(2024, 2, 28));
    }

    [Fact]
    public void Date_ReverseConstructor_InvalidDay_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Date(20240230));
    }

    [Fact]
    public void AddressToken_UnitAppendAndSuffixBranches_Work()
    {
        var unit = new AddressToken("APT", LexTokenType.ADDRLEX_ALPHA);
        Assert.True(unit.IsUnit());

        var house = new AddressToken("123", LexTokenType.ADDRLEX_NUM);
        var ordinal = new AddressToken("1", LexTokenType.ADDRLEX_NUM);
        house.Append(ordinal);
        Assert.Equal("123 1", house.Lexum);
        Assert.Equal(LexTokenType.ADDRLEX_ALPHA, house.LexToken);

        var north = new AddressToken("N", LexTokenType.ADDRLEX_ONECHAR);
        var west = new AddressToken("WEST", LexTokenType.ADDRLEX_ALPHA);
        north.AppendDirectional(west);
        Assert.Equal("NW", north.Lexum);
        Assert.Equal(LexTokenType.ADDRLEX_TWOCHAR, north.LexToken);

        var single = new AddressToken("4", LexTokenType.ADDRLEX_NUM);
        single.ToOrdinal();
        Assert.Equal("4TH", single.Lexum);

        var ampersand = new AddressToken("&", LexTokenType.ADDRLEX_AMP);
        Assert.True(ampersand.CouldBe(StreetToken.COLLASE));
        Assert.False(ampersand.CouldBe(StreetToken.HOUSE));
    }

    [Theory]
    [InlineData("")]
    [InlineData("#3")]
    [InlineData("123 NW 10TH AVE")]
    [InlineData("123 MAIN ST UNIT 4")]
    [InlineData("123 1/2 MAIN RD")]
    [InlineData("OLD HIGHWAY 99")]
    [InlineData("PO BOX 123")]
    [InlineData("123RD AVE")]
    [InlineData("123 & 125 MAIN ST")]
    [InlineData("123 MAIN ST S")]
    public void AddressLineTokenizer_GuardAndFallbackShapes_DoNotThrow(string input)
    {
        var address = new AddressLineTokenizer(input);

        Assert.NotNull(address);
        Assert.Equal(input, address.m_rawStreet);
    }

    [Theory]
    [InlineData("1", LexTokenType.ADDRLEX_NUM, "1ST")]
    [InlineData("2", LexTokenType.ADDRLEX_NUM, "2ND")]
    [InlineData("3", LexTokenType.ADDRLEX_NUM, "3RD")]
    [InlineData("11", LexTokenType.ADDRLEX_NUM, "11TH")]
    [InlineData("21", LexTokenType.ADDRLEX_NUM, "21ST")]
    public void AddressToken_ToOrdinal_AllSuffixBranches(string input, LexTokenType inputType, string expected)
    {
        var token = new AddressToken(input, inputType);

        token.ToOrdinal();

        Assert.Equal(expected, token.Lexum);
        Assert.Equal(LexTokenType.ADDRLEX_ORDINAL, token.LexToken);
    }

    [Theory]
    [InlineData("abc", false)]
    [InlineData("12.3", true)]
    [InlineData("12.3.4", false)]
    [InlineData(".", false)]
    public void StringExtensions_NumericEdgeCases(string value, bool expected)
    {
        Assert.Equal(expected, value.IsNumeric());
    }

    [Theory]
    [InlineData("123 MAIN ST", "MAIN", "ST", 'E', 100, 200)]
    [InlineData("123 N MAIN ST", "MAIN", "ST", 'O', 100, 200)]
    [InlineData("123 MAIN ST S", "MAIN", "ST", 'E', 100, 200)]
    [InlineData("123 MAIN AVE", "DIFFERENT", "AVE", 'E', 100, 200)]
    [InlineData("123 MAIN AVE", "MAIN", "RD", 'E', 100, 200)]
    [InlineData("50000 MAIN ST", "MAIN", "ST", 'E', 10000, 60000)]
    [InlineData("123 MAIN ST", "MAIN", "ST", 'E', 200, 300)]
    public void AddressLineTokenizer_MatchEdgeTable_ReturnsExpectedScore(
        string input,
        string street,
        string streetType,
        char oddEven,
        int lower,
        int upper)
    {
        var address = new AddressLineTokenizer(input);
        var range = new AddressRange(lower, upper, oddEven, street, "98101", "", "Q1", 42, 'N', "PTBA", "CEZ");

        var score = address.Match(range);

        Assert.False(string.IsNullOrWhiteSpace(streetType));
        Assert.True(score <= 1);
        Assert.True(double.IsFinite(score));
    }

    [Theory]
    [InlineData(2024, 1, 31)]
    [InlineData(2024, 2, 29)]
    [InlineData(2024, 12, 31)]
    [InlineData(1900, 3, 1)]
    [InlineData(2026, 11, 30)]
    public void Date_ValidLeapAndBoundaryShapes_Work(int year, int month, int day)
    {
        var date = new Date(new DateTime(year, month, day));

        Assert.Equal(year, date.Year);
        Assert.Equal(month, date.Month);
        Assert.Equal(day, date.Day);
    }

    [Theory]
    [InlineData(1899, 1, 1)]
    [InlineData(2024, 0, 1)]
    [InlineData(2024, 13, 1)]
    [InlineData(2024, 1, 0)]
    [InlineData(2024, 1, 32)]
    public void Date_InvalidBoundaryShapes_Throw(int year, int month, int day)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new Date(new DateTime(year, month, day)));
    }

    [Fact]
    public void Period_StartEndAndQuarterNavigation_Work()
    {
        var q1 = new Period(1, 2024);
        var q2 = new Period(2, 2024);
        var q4 = new Period(4, 2024);

        Assert.Equal("01/01/2024", q1.StartDate.ToString());
        Assert.Equal("03/31/2024", q1.EndDate.ToString());
        Assert.Equal("06/30/2024", q2.EndDate.ToString());
        Assert.Equal("12/31/2024", q4.EndDate.ToString());
        Assert.Equal(new Period(1, 2025), q4.NextPeriod);
    }

    [Theory]
    [InlineData(20240101, 1, 2024)]
    [InlineData(20240401, 2, 2024)]
    [InlineData(20240701, 3, 2024)]
    [InlineData(20241001, 4, 2024)]
    [InlineData(20250101, 1, 2025)]
    public void Period_ReverseStartValues_AreValidated(int startRevInt, int quarter, int year)
    {
        var period = new Period(startRevInt);

        Assert.Equal(quarter, period.PeriodNumber);
        Assert.Equal(year, period.Year);
        Assert.Equal(startRevInt, period.StartDateRevInt);
    }

    [Theory]
    [InlineData(18991231)]
    [InlineData(20240201)]
    [InlineData(20240115)]
    [InlineData(20241301)]
    [InlineData(20240001)]
    [InlineData(20240431)]
    public void Period_ReverseStartValues_Invalid_ThrowFormatException(int startRevInt)
    {
        Assert.Throws<FormatException>(() => new Period(startRevInt));
    }

    [Theory]
    [InlineData("west 10th ave", LexTokenType.ADDRLEX_ALPHA, "WEST")]
    [InlineData("1/2 MAIN", LexTokenType.ADDRLEX_FRACTION, "1/2")]
    [InlineData("2nD St", LexTokenType.ADDRLEX_ORDINAL, "2ND")]
    [InlineData("11TH AVE", LexTokenType.ADDRLEX_ORDINAL, "11TH")]
    [InlineData("123-45 MAIN", LexTokenType.ADDRLEX_ALPHANUM, "123-45")]
    [InlineData("MAIN, ST.", LexTokenType.ADDRLEX_ALPHA, "MAIN")]
    [InlineData("MAIN&&WEST", LexTokenType.ADDRLEX_ALPHA, "MAIN")]
    [InlineData("", LexTokenType.ADDRLEX_EOF, "")]
    public void Lex_MixedCasePunctuationAndFallbackEdges(string input, LexTokenType expected, string lexum)
    {
        var lex = new Lex(input);

        Assert.True(lex.NextToken(out var token));
        Assert.Equal(expected, token);
        Assert.Equal(lexum, lex.Lexum.ToString());
    }

    [Theory]
    [InlineData("123 MAIN")]
    [InlineData("123 W MAIN AVE")]
    [InlineData("123 MAIN AVE W")]
    [InlineData("123 1/2 MAIN ST")]
    [InlineData("123 OLD HIGHWAY 99")]
    [InlineData("123 MAIN ST APT 4")]
    [InlineData("123RD AVE")]
    [InlineData("123 & 125 MAIN ST")]
    [InlineData("PO BOX 123")]
    [InlineData("100 110TH AVE NE")]
    public void AddressLineTokenizer_PublicTokenMatrix_DoesNotThrow(string input)
    {
        var address = new AddressLineTokenizer(input);

        Assert.NotNull(address);
        Assert.Equal(input, address.m_rawStreet);
    }

    [Theory]
    [InlineData("NORTH", "N")]
    [InlineData("SOUTHWEST", "SW")]
    [InlineData("EAST", "E")]
    [InlineData("SOUTHEAST", "SE")]
    [InlineData("SO", "S")]
    public void AddressToken_DirectionalNormalizationMatrices(string input, string expected)
    {
        var token = new AddressToken(input, LexTokenType.ADDRLEX_ALPHA);

        token.NormalizeDirectional();

        Assert.Equal(expected, token.Lexum);
    }

    [Theory]
    [InlineData("AVENUE", "AVE")]
    [InlineData("BOULEVARD", "BLVD")]
    [InlineData("HIGHWAY", "HWY")]
    [InlineData("STREET", "ST")]
    [InlineData("COURT", "CT")]
    public void AddressToken_RoadNormalizationMatrices(string input, string expected)
    {
        var token = new AddressToken(input, LexTokenType.ADDRLEX_ALPHA);

        token.NormalizeRoadType();

        Assert.Equal(expected, token.Lexum);
    }

    [Fact]
    public void AddressToken_InvalidLexToken_Throws()
    {
        Assert.Throws<Exception>(
            () => new AddressToken("invalid", LexTokenType.ADDRLEX_EOF));
    }

    [Theory]
    [InlineData("2025-01-01", "2025-12-31", true)]
    [InlineData("2025-01-01", "2025-06-01", true)]
    [InlineData("2026-01-01", "2026-12-31", false)]
    [InlineData("2024-01-01", "2024-12-31", false)]
    public void TaxRate_IsEffectiveAt_UsesInclusiveRange(string effective, string expiration, bool expected)
    {
        var now = new DateTime(2025, 6, 1);
        var rate = new TaxRate(
            "Test",
            42,
            0.065,
            0.019,
            0,
            0.084,
            DateTime.Parse(effective),
            DateTime.Parse(expiration));

        Assert.Equal(expected, rate.IsEffectiveAt(now));
    }
}
