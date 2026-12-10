using System.Text;

namespace PS7ISE;

/// <summary>
/// Turns the pseudo console's output (UTF-8 bytes with VT escape sequences) into plain text.
/// Only text written to the console directly comes through here, mostly questions from
/// programs, so this keeps the characters and line breaks and drops colours, cursor moves,
/// window titles and other terminal codes. Keeps its state between chunks, because a
/// sequence or a UTF-8 character can be split across two reads.
/// </summary>
public sealed class ConsoleTextFilter
{
    private enum State { Text, Escape, Csi, OscOrDcs, OscEscape }

    private readonly Decoder _decoder = new UTF8Encoding(false).GetDecoder();
    private readonly StringBuilder _params = new();
    private State _state;

    public string Feed(byte[] buffer, int count)
    {
        var chars = new char[_decoder.GetCharCount(buffer, 0, count)];
        int n = _decoder.GetChars(buffer, 0, count, chars, 0);
        var sb = new StringBuilder(n);
        for (int i = 0; i < n; i++)
        {
            char c = chars[i];
            switch (_state)
            {
                case State.Text:
                    if (c == '\u001B') _state = State.Escape;
                    else if (c == '\n' || c == '\t' || c >= ' ') sb.Append(c);
                    // \r and other control characters are dropped; \n alone marks line ends.
                    break;

                case State.Escape:
                    if (c == '[') { _state = State.Csi; _params.Clear(); }
                    else if (c == ']' || c == 'P') _state = State.OscOrDcs;
                    else _state = State.Text; // two-character sequence, e.g. ESC 7
                    break;

                case State.Csi:
                    if (c >= '@' && c <= '~')
                    {
                        // The pseudo console writes runs of spaces as "cursor forward n".
                        if (c == 'C')
                            sb.Append(' ', int.TryParse(_params.ToString(), out int k) && k > 0 ? Math.Min(k, 500) : 1);
                        _state = State.Text;
                    }
                    else _params.Append(c);
                    break;

                case State.OscOrDcs: // runs until BEL or ESC \
                    if (c == '\u0007') _state = State.Text;
                    else if (c == '\u001B') _state = State.OscEscape;
                    break;

                case State.OscEscape:
                    _state = c == '\\' ? State.Text : State.OscOrDcs;
                    break;
            }
        }
        return sb.ToString();
    }
}
