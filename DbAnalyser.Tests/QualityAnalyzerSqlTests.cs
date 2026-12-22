using DbAnalyser.Analyzers;
using DbAnalyser.Models.Relationships;
using DbAnalyser.Models.Schema;
using DbAnalyser.Providers;
using NSubstitute;

namespace DbAnalyser.Tests;

public class QualityAnalyzerSqlTests
{
    [Theory]
    [InlineData("sqlserver", "ALTER TABLE [S].[T] ADD CONSTRAINT [FK_T_P_C] FOREIGN KEY ([C]) REFERENCES [S].[P] ([Id]);")]
    [InlineData("oracle", "ALTER TABLE \"S\".\"T\" ADD CONSTRAINT \"FK_T_P_C\" FOREIGN KEY (\"C\") REFERENCES \"S\".\"P\" (\"Id\");")]
    [InlineData("postgresql", "ALTER TABLE \"S\".\"T\" ADD CONSTRAINT \"FK_T_P_C\" FOREIGN KEY (\"C\") REFERENCES \"S\".\"P\" (\"Id\");")]
    public async Task SuggestedForeignKeys_UseTheQuotesOfTheDatabase(string providerType, string expected)
    {
        var context = new AnalysisContext
        {
            Provider = Substitute.For<IDbProvider>(),
            CatalogQueries = Substitute.For<ICatalogQueries>(),
            PerformanceQueries = Substitute.For<IPerformanceQueries>(),
            ServerQueries = Substitute.For<IServerQueries>(),
            ProviderType = providerType
        };
        var relationships = new RelationshipMap();
        relationships.ImplicitRelationships.Add(new ImplicitRelationship("S", "T", "C", "S", "P", "Id", 0.9, "test"));
        var result = new AnalysisResult { Schema = new DatabaseSchema(), Relationships = relationships };

        await new QualityAnalyzer().AnalyzeAsync(context, result);

        Assert.Equal(expected, Assert.Single(result.QualityIssues!).Recommendation);
    }
}
