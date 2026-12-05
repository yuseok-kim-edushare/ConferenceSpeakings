using Demo.Mcp.Read;

namespace Demo.Tests;

public sealed class ReadGuardAndDictionaryTests
{
    private readonly DemoQueryGuard _guard = new();

    [Theory]
    [InlineData("SELECT 1")]
    [InlineData("SELECT 1;")]
    [InlineData("  select CustomerCode from dbo.Customer")]
    [InlineData("WITH cte AS (SELECT 1 AS n) SELECT n FROM cte")]
    [InlineData("-- 설명\nSELECT CustomerCode FROM dbo.Customer")]
    [InlineData("/* 설명 */ SELECT 1")]
    public void Query_guard_allows_a_single_select(string sql) => _guard.ValidateSelect(sql);

    [Theory]
    [InlineData("UPDATE dbo.SalesOrder SET Status = N'Draft'")]
    [InlineData("SELECT 1; SELECT 2")]
    [InlineData("DELETE FROM dbo.Customer")]
    [InlineData("DROP TABLE dbo.Customer")]
    [InlineData("EXEC sp_help")]
    [InlineData("SELECT * FROM dbo.Customer WHERE Name LIKE '%update%'")]
    public void Query_guard_rejects_writes_and_extra_statements(string sql) =>
        Assert.Throws<InvalidOperationException>(() => _guard.ValidateSelect(sql));

    [Fact]
    public void Query_guard_rejects_an_empty_query_and_a_bad_identifier()
    {
        Assert.Throws<ArgumentException>(() => _guard.ValidateSelect("   "));
        _guard.ValidateIdentifier("dbo.Customer");
        _guard.ValidateIdentifier("Customer");
        Assert.Throws<InvalidOperationException>(() => _guard.ValidateIdentifier("dbo.Customer;drop"));
        Assert.Throws<InvalidOperationException>(() => _guard.ValidateIdentifier("dbo.Customer.Name"));
    }

    [Fact]
    public void Read_connection_must_target_the_replica()
    {
        Assert.Throws<InvalidOperationException>(() =>
            new ReadDb("Server=localhost;Database=DemoERP;Integrated Security=True;TrustServerCertificate=True"));

        _ = new ReadDb("Server=localhost;Database=DemoERP_Read;Integrated Security=True;TrustServerCertificate=True");
    }

    [Fact]
    public void Dictionary_search_weights_keywords_and_filters_by_domain()
    {
        var dictionary = new DemoDictionaryService(FindDictionaryRoot());

        var domain = Assert.Single(dictionary.ListDomains());
        Assert.Equal("영업", domain.Domain);
        Assert.Equal(3, domain.TableCount);

        var delivery = dictionary.Search("납품", 5);
        var top = Assert.Single(delivery);
        Assert.Equal("dbo.SalesOrder", top.Table);
        Assert.Equal("영업", top.Domain);
        Assert.True(top.Score >= 10);

        var article = dictionary.Get("dbo.SalesOrder");
        Assert.NotNull(article);
        Assert.True(article.Markdown.Length > 400);
        Assert.EndsWith(" …", top.Snippet);
        Assert.True(top.Snippet.Length < article.Markdown.Length);

        var bodyOnly = Assert.Single(dictionary.Search("rcsi", 5));
        Assert.Equal("dbo.Item", bodyOnly.Table);
        Assert.Equal(1, bodyOnly.Score);
        Assert.Empty(dictionary.Search("rcsi", 5, "회계"));
        Assert.Equal("dbo.Item", Assert.Single(dictionary.Search("rcsi", 5, "영업")).Table);

        Assert.Equal("dbo.Customer", dictionary.Get("Customer")!.Table);
        Assert.Equal("dbo.Item", dictionary.Get("dbo.Item")!.Table);
        Assert.Null(dictionary.Get("dbo.Missing"));
    }

    private static string FindDictionaryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "Demo.Mcp", "dictionary");
            if (Directory.Exists(candidate))
                return candidate;

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("src/Demo.Mcp/dictionary was not found.");
    }
}
