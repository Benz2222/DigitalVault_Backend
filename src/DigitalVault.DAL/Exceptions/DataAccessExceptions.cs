namespace DigitalVault.DAL.Exceptions;

/// <summary>Base type for failures raised by the Data Access Layer. Messages never contain SQL, values or connection details.</summary>
public class DataAccessException : Exception
{
    public DataAccessException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}

/// <summary>The row was changed or deleted by another operation since it was read (optimistic concurrency).</summary>
public sealed class DataConcurrencyException : DataAccessException
{
    public DataConcurrencyException(Exception? innerException = null)
        : base("The data was modified by another operation.", innerException)
    {
    }
}

/// <summary>A unique index or primary key constraint was violated.</summary>
public sealed class DataConflictException : DataAccessException
{
    public DataConflictException(Exception? innerException = null)
        : base("The data conflicts with an existing record.", innerException)
    {
    }
}
