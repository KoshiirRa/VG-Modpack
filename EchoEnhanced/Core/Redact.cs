using System.IO;

namespace EchoEnhanced
{
    /// <summary>
    /// Keeps host details out of what the HTTP API returns (issue #44, M11): status responses name a settings file
    /// only by its file name, never by its absolute path (which includes the Windows account name).
    /// </summary>
    public static class Redact
    {
        public static string FileName(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return string.Empty;
            string name = Path.GetFileName(path.Replace('\\', '/').TrimEnd('/'));
            int slash = name.LastIndexOf('/');
            return slash >= 0 ? name.Substring(slash + 1) : name;
        }
    }
}
