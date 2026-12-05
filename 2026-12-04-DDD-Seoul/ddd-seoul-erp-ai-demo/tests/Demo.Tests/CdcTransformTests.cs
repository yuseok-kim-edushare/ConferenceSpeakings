using Demo.CdcWorker.Replication;
using Demo.CdcWorker.Transforms;

namespace Demo.Tests;

public sealed class CdcTransformTests
{
    [Fact]
    public void Customer_rules_drop_pii_columns_redact_name_and_hmac_non_pii_join_key()
    {
        var policy = new ColumnTransformPolicy(ColumnTransformPolicy.DefaultHmacKey);
        var rules = policy.RulesFor("dbo.Customer");

        Assert.Contains(rules, rule => rule.Column == "ContactPhone" && rule.Mode == ColumnTransformMode.Drop);
        Assert.Contains(rules, rule => rule.Column == "ContactEmail" && rule.Mode == ColumnTransformMode.Drop);
        Assert.Contains(rules, rule => rule.Column == "TaxRegistrationNo" && rule.Mode == ColumnTransformMode.Drop);
        Assert.Contains(rules, rule => rule.Column == "ContactName" && rule.Mode == ColumnTransformMode.Static);
        Assert.Contains(rules, rule => rule.Column == "LegacyPartnerKey" && rule.Mode == ColumnTransformMode.Hash);

        Assert.True(policy.IsDropped("dbo.Customer", "ContactPhone"));
        Assert.True(policy.IsDropped("dbo.Customer", "ContactEmail"));
        Assert.True(policy.IsDropped("dbo.Customer", "TaxRegistrationNo"));
        Assert.False(policy.IsDropped("dbo.Customer", "CustomerCode"));
        Assert.False(policy.IsDropped("dbo.Customer", "LegacyPartnerKey"));

        Assert.Equal("Demo Manufacturing", policy.Transform("dbo.Customer", "CustomerName", "Demo Manufacturing"));
        Assert.Equal(ColumnTransformPolicy.RedactedPlaceholder, policy.Transform("dbo.Customer", "ContactName", "Kim Minsoo"));
        Assert.Null(policy.Transform("dbo.Customer", "LegacyPartnerKey", null));
        Assert.Throws<InvalidOperationException>(() => policy.Transform("dbo.Customer", "ContactPhone", "010-0000-1042"));
        Assert.Throws<InvalidOperationException>(() => policy.Transform("dbo.Customer", "ContactEmail", "minsoo.kim@demo-mfg.invalid"));

        var hash = Assert.IsType<string>(policy.Transform("dbo.Customer", "LegacyPartnerKey", "LEGACY-ERP-P001"));
        Assert.Equal(64, hash.Length);
        Assert.Matches("^[0-9a-f]{64}$", hash);
        Assert.Equal(ColumnTransformPolicy.ComputeHmacSha256("LEGACY-ERP-P001", ColumnTransformPolicy.DefaultHmacKey), hash);
        Assert.NotEqual(
            hash,
            new ColumnTransformPolicy("other-hmac-key").Transform("dbo.Customer", "LegacyPartnerKey", "LEGACY-ERP-P001"));
    }

    [Theory]
    [InlineData(ColumnTransformMode.Drop)]
    [InlineData(ColumnTransformMode.Static)]
    [InlineData(ColumnTransformMode.Hash)]
    public void Primary_key_cannot_be_dropped_replaced_or_hashed(ColumnTransformMode mode)
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            ColumnTransformPolicy.ThrowIfPrimaryKeyTransformed(
                "dbo.Customer",
                ["CustomerCode"],
                [new ColumnTransformRule("CustomerCode", mode)]));

        Assert.Contains("CustomerCode", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Non_key_hash_and_explicit_none_keep_the_primary_key()
    {
        ColumnTransformPolicy.ThrowIfPrimaryKeyTransformed(
            "dbo.Customer",
            ["CustomerCode"],
            [
                new ColumnTransformRule("CustomerCode", ColumnTransformMode.None),
                new ColumnTransformRule("LegacyPartnerKey", ColumnTransformMode.Hash)
            ]);

        CdcTableCatalog.EnsureMatches(new ColumnTransformPolicy(ColumnTransformPolicy.DefaultHmacKey));
    }
}
