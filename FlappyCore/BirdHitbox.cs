namespace FlappyCore;

// Mirror of wwwroot/js/bird-hitbox.js. The default bird sets the proportions
// for every skin. Wings, tail feathers and accessories are cosmetic.
internal readonly struct BirdHitbox
{
    private const double Scale = 0.9;

    // Reach encloses every pose. The tighter rear bound makes pipe scoring
    // independent of pitch and prevents a bird rotating back into a scored pipe.
    public const double Reach = 20 * Scale;
    public const double RearClearance = 16 * Scale;

    private const double BodyRadiusX = 13 * Scale;
    private const double BodyRadiusY = 12.5 * Scale;
    private const double HeadRadius = 8.5 * Scale;

    private readonly record struct Point(double X, double Y);

    private readonly Point _body, _head, _beakBaseTop, _beakTip, _beakBaseBottom;
    private readonly double _xx, _xy, _yy;

    public BirdHitbox(double angle)
    {
        double cos = Math.Cos(angle), sin = Math.Sin(angle);
        Point ScaleAndRotate(double x, double y) => new(Scale * (x * cos - y * sin), Scale * (x * sin + y * cos));

        _body = ScaleAndRotate(-2, 2);
        _head = ScaleAndRotate(6, -5);
        _beakBaseTop = ScaleAndRotate(11, -5);
        _beakTip = ScaleAndRotate(19, -2);
        _beakBaseBottom = ScaleAndRotate(10, 0);

        const double inverseX = 1 / (BodyRadiusX * BodyRadiusX);
        const double inverseY = 1 / (BodyRadiusY * BodyRadiusY);
        _xx = cos * cos * inverseX + sin * sin * inverseY;
        _xy = cos * sin * (inverseX - inverseY);
        _yy = sin * sin * inverseX + cos * cos * inverseY;
    }

    // Rectangle edges are relative to the bird's origin. As with the old box,
    // touching a pipe edge counts only after the hitbox overlaps it.
    public bool Overlaps(double left, double top, double right, double bottom)
    {
        if (left >= right || top >= bottom) return false;

        double headX = Math.Clamp(_head.X, left, right) - _head.X;
        double headY = Math.Clamp(_head.Y, top, bottom) - _head.Y;
        return headX * headX + headY * headY < HeadRadius * HeadRadius
            || BodyOverlaps(left - _body.X, top - _body.Y, right - _body.X, bottom - _body.Y)
            || BeakOverlaps(left, top, right, bottom);
    }

    private bool BodyOverlaps(double left, double top, double right, double bottom)
    {
        // Minimize the ellipse's quadratic over the rectangle. The minimum
        // is either at the origin or at a stationary point on an edge,
        // clamped to that edge's endpoints.
        return (left <= 0 && right >= 0 && top <= 0 && bottom >= 0)
            || InsideBody(left, Math.Clamp(-_xy * left / _yy, top, bottom))
            || InsideBody(right, Math.Clamp(-_xy * right / _yy, top, bottom))
            || InsideBody(Math.Clamp(-_xy * top / _xx, left, right), top)
            || InsideBody(Math.Clamp(-_xy * bottom / _xx, left, right), bottom);
    }

    private bool InsideBody(double x, double y) =>
        _xx * x * x + 2 * _xy * x * y + _yy * y * y < 1 - 1e-12;

    private bool BeakOverlaps(double left, double top, double right, double bottom)
    {
        // Separating axes: the rectangle's X/Y axes and the three beak edges.
        if (left >= Math.Max(_beakBaseTop.X, Math.Max(_beakTip.X, _beakBaseBottom.X))
            || right <= Math.Min(_beakBaseTop.X, Math.Min(_beakTip.X, _beakBaseBottom.X))
            || top >= Math.Max(_beakBaseTop.Y, Math.Max(_beakTip.Y, _beakBaseBottom.Y))
            || bottom <= Math.Min(_beakBaseTop.Y, Math.Min(_beakTip.Y, _beakBaseBottom.Y)))
            return false;

        return OnInsideOfEdge(_beakBaseTop, _beakTip, left, top, right, bottom)
            && OnInsideOfEdge(_beakTip, _beakBaseBottom, left, top, right, bottom)
            && OnInsideOfEdge(_beakBaseBottom, _beakBaseTop, left, top, right, bottom);
    }

    private static bool OnInsideOfEdge(Point a, Point b, double left, double top, double right, double bottom)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        // Choose the rectangle corner furthest inside this directed edge.
        double x = dy > 0 ? left : right;
        double y = dx > 0 ? bottom : top;
        return dx * (y - a.Y) - dy * (x - a.X) > 0;
    }
}
