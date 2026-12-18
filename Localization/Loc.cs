namespace BmwCarDataClient.Localization
{
    /// <summary>
    /// Short helper for translated texts built in code (status and error messages):
    /// Loc.T("Key") or Loc.T("Key", arg0, arg1). "\n" in a resource value becomes a line break.
    /// </summary>
    public static class Loc
    {
        public static string T(string key, params object?[] args)
        {
            var text = TranslationSource.Instance[key].Replace("\\n", "\n");
            return args.Length == 0 ? text : string.Format(text, args);
        }
    }
}
