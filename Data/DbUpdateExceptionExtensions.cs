using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace QuotesApi.Data;

public static class DbUpdateExceptionExtensions
{
    /// <summary>True if the row already exists (unique index or primary key).</summary>
    public static bool IsUniqueKeyViolation(this DbUpdateException exception) =>
        exception.InnerException is SqlException { Number: 2601 or 2627 };
}
