namespace Humans.Base.Hosting;

/// <summary>
/// Start-up stopped part-way through changing the database, and going on would run the app on a database that is
/// neither the old shape nor the new one. The Shell answers it with the "what's wrong" page instead of the app.
/// </summary>
internal sealed class StartupHaltException(string message, Exception? inner = null) : Exception(message, inner);
