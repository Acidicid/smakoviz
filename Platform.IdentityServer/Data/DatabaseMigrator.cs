using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace Platform.IdentityServer.Data;

/// <summary>
/// Застосування міграцій при старті. Якщо міграції ще не згенеровано (create-migrations.ps1 не запускали),
/// сервіс не падає: створює таблиці зі знімка моделі й пише попередження — щоб уся платформа запустилась,
/// а міграції можна було додати пізніше. З міграціями — звичайний MigrateAsync.
/// </summary>
public static class DatabaseMigrator
{
    public static async Task MigrateOrCreateAsync(DbContext db, ILogger logger)
    {
        var name = db.GetType().Name;
        if (db.Database.GetMigrations().Any())
        {
            await db.Database.MigrateAsync();
            logger.LogInformation("{Context}: migrations applied", name);
            return;
        }

        logger.LogWarning("{Context}: no migrations found — creating tables from the model. Run create-migrations.ps1!", name);
        var creator = db.GetService<IRelationalDatabaseCreator>();
        if (!await creator.ExistsAsync())
            await creator.CreateAsync();
        try
        {
            await creator.CreateTablesAsync();
        }
        catch (SqlException ex) when (ex.Number == 2714)   // таблиці вже є (інший контекст у тій самій базі або повторний старт)
        {
            logger.LogInformation("{Context}: tables already exist", name);
        }
    }
}
