using System.Data.Common;

namespace Demo.Erp;

public interface IDemoDbConnectionFactory
{
    Task<DbConnection> OpenConnectionAsync(CancellationToken ct);
}
