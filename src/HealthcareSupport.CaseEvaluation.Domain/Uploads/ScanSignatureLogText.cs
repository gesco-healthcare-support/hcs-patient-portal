using System.Linq;

namespace HealthcareSupport.CaseEvaluation.Uploads;

/// <summary>
/// The malware-scan signature as it may be written to a log line.
/// </summary>
/// <remarks>
/// <para>
/// The signature is the threat name clamd sends back over its socket, and
/// <see cref="ClamdUploadScanner"/> already refuses a name with a space or a control character. It
/// is still a value that arrived from outside the process, so every log line that carries it goes
/// through here. Without this, a line break in the name could forge a second log entry
/// (log forging). Every control character is removed, not only CR and LF, because a terminal
/// escape is as misleading in a console log as a new line.
/// </para>
/// <para>
/// The trailing CR/LF replaces are redundant after the control-character filter. They are kept
/// as the form the code scanner recognises as a log-forging sanitizer.
/// </para>
/// </remarks>
public static class ScanSignatureLogText
{
    /// <summary>The signature with every control character removed; empty for null.</summary>
    public static string ForLog(string? signature)
    {
        if (string.IsNullOrEmpty(signature))
        {
            return string.Empty;
        }

        var visible = new string(signature.Where(c => !char.IsControl(c)).ToArray());
        return visible.Replace("\r", string.Empty).Replace("\n", string.Empty);
    }
}
