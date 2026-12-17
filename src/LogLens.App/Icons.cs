namespace LogLens.App;

/// <summary>
/// The Fluent UI System Icons glyphs that code picks (Themes/Icons.xaml has the same codes for XAML). Status glyphs
/// are from the Filled font, the rest from the Regular font.
/// </summary>
public static class Icons
{
    // Filled
    public const string StatusError = "";   // error_circle
    public const string StatusWarning = ""; // warning
    public const string StatusInfo = "";    // info

    // Regular
    public const string Waiting = "";       // clock
    public const string Log = "";           // document_text

    /// <summary>The model's eight categories, plus the folder for groups without one yet.</summary>
    public static string Category(string? category) => category switch
    {
        "database" => "",          // database
        "external-service" => "",  // cloud
        "configuration" => "",     // settings
        "code-bug" => "",          // bug
        "validation" => "",        // task_list_square_ltr
        "auth" => "",              // lock_closed
        "infrastructure" => "",    // server
        _ => "",                   // folder
    };
}
