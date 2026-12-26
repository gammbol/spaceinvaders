namespace SpaceInvadersClient.Game;

public enum ControlKey { Left, Right, A, D, Fire }

public sealed class InputState
{
    private readonly HashSet<ControlKey> pressed = new();
    public void Set(ControlKey key, bool down)
    {
        if (down) pressed.Add(key);
        else pressed.Remove(key);
    }
    public void Clear() => pressed.Clear();
    public (int Move, bool Fire) Current
    {
        get
        {
            bool left = pressed.Contains(ControlKey.Left) || pressed.Contains(ControlKey.A);
            bool right = pressed.Contains(ControlKey.Right) || pressed.Contains(ControlKey.D);
            return ((right ? 1 : 0) - (left ? 1 : 0), pressed.Contains(ControlKey.Fire));
        }
    }
}
