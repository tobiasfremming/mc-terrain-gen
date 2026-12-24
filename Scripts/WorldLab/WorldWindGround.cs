// The saved world's own ground for the wind (IWindTerrain adds to the map's 222 m heights): with it the wind of the years knows the world's ridges and hollows.
public sealed class WorldWindGround : IWindTerrain
{
    readonly WorldData _world; readonly WindModel _map;      // map: a model of the same world without a terrain, for the heights to add to
    public WorldWindGround(WorldData world, WindModel map) { _world = world; _map = map; }
    public float Height(double mx, double mz, float filter) => _world.Height(mx, mz, 4) - _map.MapElevation(mx, mz);      // 4 octaves: down to about the wind's 32 m
}
