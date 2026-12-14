using System.Text.Json.Serialization;

namespace ClipSidePanel.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ClipContentType
{
    Text = 0,
    Link = 1,
    Image = 2,
    Secret = 3
}
