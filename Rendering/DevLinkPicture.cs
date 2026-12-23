using CodexEngine.Runtime;
using Microsoft.Xna.Framework.Graphics;
using Color = Microsoft.Xna.Framework.Color;

namespace CodexEngine.DevLink;

/// <summary>Gives the editor the picture it asked for. At the end of a game's Draw: <c>link?.AnswerPicture(GraphicsDevice);</c></summary>
public static class DevLinkPicture
{
    /// <summary>Nothing unless one was asked for; then the back buffer is read, which holds that one frame up.</summary>
    public static void AnswerPicture(this DevLinkServer link, GraphicsDevice device)
    {
        if (!link.PictureWanted) return;
        int w = device.PresentationParameters.BackBufferWidth, h = device.PresentationParameters.BackBufferHeight;
        var pixels = new Color[w * h];
        device.GetBackBufferData(pixels);
        var rgb = new byte[w * h * 3];
        for (int i = 0; i < pixels.Length; i++) (rgb[i * 3], rgb[i * 3 + 1], rgb[i * 3 + 2]) = (pixels[i].R, pixels[i].G, pixels[i].B);
        link.SendPicture(new PngImage { Width = w, Height = h, Channels = 3, Data = rgb }.Encode());
    }
}
