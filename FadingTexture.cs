using System;
using SFML.Graphics;
using SFML.System;

namespace KeyOverlay
{
    internal sealed class FadingTexture : Drawable, IDisposable
    {
        private readonly VertexArray _quad = new(PrimitiveType.Quads, 4);

        public void Update(Color backgroundColor, float width, float height)
        {
            var topColor = new Color(backgroundColor.R, backgroundColor.G, backgroundColor.B, 255);
            var bottomColor = new Color(backgroundColor.R, backgroundColor.G, backgroundColor.B, 0);

            _quad[0] = new Vertex(new Vector2f(0f, 0f), topColor);
            _quad[1] = new Vertex(new Vector2f(width, 0f), topColor);
            _quad[2] = new Vertex(new Vector2f(width, height), bottomColor);
            _quad[3] = new Vertex(new Vector2f(0f, height), bottomColor);
        }

        public void Draw(RenderTarget target, RenderStates states)
        {
            target.Draw(_quad, states);
        }

        public void Dispose()
        {
            _quad.Dispose();
        }
    }
}
