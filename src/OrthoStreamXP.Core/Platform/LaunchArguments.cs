using System.Text;

namespace OrthoStreamXP;

internal static class LaunchArguments
{
    internal static IReadOnlyList<string> Parse(string? arguments)
    {
        if (arguments is null) return [];
        if (arguments.Contains('\0')) throw new SettingsException("X-Plane arguments cannot contain a NUL character.");
        var result = new List<string>();
        var token = new StringBuilder();
        bool quoted = false, started = false;
        for (int i = 0; i < arguments.Length;)
        {
            char c = arguments[i];
            if (!quoted && char.IsWhiteSpace(c))
            {
                if (started) result.Add(token.ToString());
                token.Clear();
                started = false;
                i++;
                continue;
            }

            started = true;
            int slashes = 0;
            while (i < arguments.Length && arguments[i] == '\\')
            {
                i++;
                slashes++;
            }

            if (i < arguments.Length && arguments[i] == '"')
            {
                token.Append('\\', slashes / 2);
                if (slashes % 2 == 0) quoted = !quoted;
                else token.Append('"');
                i++;
            }
            else
            {
                token.Append('\\', slashes);
                if (slashes == 0) token.Append(arguments[i++]);
            }
        }

        if (quoted) throw new SettingsException("X-Plane arguments contain an unmatched double quote.");
        if (started) result.Add(token.ToString());
        return result;
    }
}
