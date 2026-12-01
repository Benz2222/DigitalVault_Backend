using DigitalVault.DAL.Context;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace DigitalVault.Tests.TestInfrastructure;

/// <summary>Builds the finalized relational (design-time) model of AppDbContext without touching any database.</summary>
public static class ModelFixture
{
    private static readonly Lazy<IModel> Lazy = new(Build);

    public static IModel Model => Lazy.Value;

    private static IModel Build()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer("Server=(localdb)\\unused;Database=never_connected;Trusted_Connection=True")
            .Options;
        using var ctx = new AppDbContext(options);
        return ctx.GetService<IDesignTimeModel>().Model;
    }

    public static IEntityType ByTable(string table) =>
        Model.GetEntityTypes().Single(e => e.GetTableName() == table);

    public static IEnumerable<IEntityType> DalEntities =>
        Model.GetEntityTypes().Where(e => e.GetTableName() is not null);
}
