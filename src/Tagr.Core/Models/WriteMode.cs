namespace Tagr.Core.Models;

public enum WriteMode
{
    /// <summary>Only set tags that are currently empty.</summary>
    FillIn,

    /// <summary>Replace existing tags with the matched values.</summary>
    Overwrite,
}
