using System.IO;
using System.Text.Json;

namespace Avtl;

internal sealed record VideoSetting(string Field, object Value)
{
    public object ToRequest() => new
    {
        path = ("session_settings.video." + Field).Split('.').Select(Name => new { Name }),
        value = Value
    };
}

internal sealed record VideoCompatibility(VideoSetting[] Changes, int SourceLimit, bool NeedsRestart)
{
    public static VideoCompatibility Inspect(JsonElement session)
    {
        var video = session.GetProperty("session_settings").GetProperty("video");
        var resolution = video.GetProperty("transcoding_view_resolution");
        var changes = new List<VideoSetting>();
        int limit = 0;
        switch (resolution.GetProperty("variant").GetString())
        {
            case "Absolute":
                var absolute = resolution.GetProperty("Absolute");
                int width = absolute.GetProperty("width").GetInt32();
                if (width < 32) throw new InvalidDataException("Invalid ALVR video width.");
                if (width > VideoProbe.MaxEyeWidth)
                {
                    changes.Add(new("transcoding_view_resolution.Absolute.width",VideoProbe.MaxEyeWidth));
                    if (absolute.GetProperty("height").GetProperty("set").GetBoolean())
                        changes.Add(new("transcoding_view_resolution.Absolute.height.set",false));
                }
                break;
            case "Scale":
                // ALVR multiplies the client's suggested eye size by Scale before aligning down.
                // Cap that suggestion only when needed, without rewriting a user's scale setting.
                double scale = resolution.GetProperty("Scale").GetDouble();
                if (!(scale > 0 && scale <= VideoProbe.MaxEyeWidth / 32))
                    throw new InvalidDataException("Invalid ALVR video scale.");
                limit = (int)Math.Min(65535,Math.Floor(VideoProbe.MaxEyeWidth / scale));
                break;
            default: throw new InvalidDataException("Unknown ALVR video resolution mode.");
        }
        if (video.GetProperty("foveated_encoding").GetProperty("enabled").GetBoolean())
            changes.Add(new("foveated_encoding.enabled",false));
        if (video.GetProperty("encoder_config").GetProperty("hdr").GetProperty("enable_hdr").GetBoolean())
            changes.Add(new("encoder_config.hdr.enable_hdr",false));

        // The driver cache is ALVR's responsibility. Never patch it to bypass a required restart.
        var driver = session.GetProperty("openvr_config");
        bool reload = driver.GetProperty("eye_resolution_width").GetInt32() > VideoProbe.MaxEyeWidth ||
            driver.GetProperty("enable_foveated_encoding").GetBoolean() || driver.GetProperty("enable_hdr").GetBoolean();
        return new(changes.ToArray(),limit,reload);
    }
}
