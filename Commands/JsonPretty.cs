using System;
using System.Text;

namespace KeyboardTyper;

// Turns the compact JSON that most service commands return into indented text for the output box.
internal static class JsonPretty
{
    public static bool TryFormat(string? text, out string formatted)
    {
        formatted = text ?? "";
        if (string.IsNullOrWhiteSpace(text))
            return false;
        string json = text!.Trim();
        if (json.Length < 2 || json[0] != '{' && json[0] != '[')
            return false;
        if (json[json.Length - 1] != '}' && json[json.Length - 1] != ']')
            return false;
        var builder = new StringBuilder(json.Length + 128);
        int depth = 0;
        bool inString = false, escaped = false;
        for (int i = 0; i < json.Length; i++)
        {
            char current = json[i];
            if (inString)
            {
                builder.Append(current);
                if (escaped)
                    escaped = false;
                else if (current == '\\')
                    escaped = true;
                else if (current == '"')
                    inString = false;
                continue;
            }
            switch (current)
            {
                case '"':
                    inString = true;
                    builder.Append(current);
                    break;
                case '{':
                case '[':
                {
                    char close = current == '{' ? '}' : ']';
                    int next = i + 1;
                    while (next < json.Length && char.IsWhiteSpace(json[next]))
                        next++;
                    if (next < json.Length && json[next] == close)
                    {
                        builder.Append(current).Append(close);
                        i = next;
                        break;
                    }
                    builder.Append(current);
                    depth++;
                    builder.Append(Environment.NewLine).Append(' ', depth * 2);
                    break;
                }
                case '}':
                case ']':
                    depth--;
                    if (depth < 0)
                        return false;
                    builder.Append(Environment.NewLine).Append(' ', depth * 2).Append(current);
                    break;
                case ',':
                    builder.Append(',').Append(Environment.NewLine).Append(' ', depth * 2);
                    break;
                case ':':
                    builder.Append(": ");
                    break;
                default:
                    if (!char.IsWhiteSpace(current))
                        builder.Append(current);
                    break;
            }
        }
        if (inString || depth != 0)
            return false;
        formatted = builder.ToString();
        return true;
    }
}
