namespace CatalogEngine;

/// <summary>Base type for errors that a caller is expected to show to a user (as opposed to programming errors).</summary>
public class CatalogEngineException : Exception
{
    public CatalogEngineException()
    {
    }

    public CatalogEngineException(string message)
        : base(message)
    {
    }

    public CatalogEngineException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }
}
