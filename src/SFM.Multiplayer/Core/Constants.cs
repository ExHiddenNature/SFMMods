namespace SFM.Multiplayer.Core;

public static class Constants
{
    public static readonly uint NETWORK_MAGIC = ((uint)'S' << 24) | ((uint)'F' << 16) | ((uint)'M' << 8) | ((uint)'\0' << 0);
}
