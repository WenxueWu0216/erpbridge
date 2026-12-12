namespace ErpBridge.Infrastructure;

public enum DatabaseProvider { SqlServer, Postgres }

public sealed class DatabaseOptions
{
    public const string Section = "Database";

    public DatabaseProvider Provider { get; set; } = DatabaseProvider.SqlServer;
    public string ConnectionString { get; set; } = string.Empty;
    public bool MigrateOnStartup { get; set; } = true;
}
