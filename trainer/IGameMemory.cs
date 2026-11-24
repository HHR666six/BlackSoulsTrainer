namespace BlackSoulsTrainer;
public interface IGameMemory
{
    bool TryRead(long address, int length, out byte[] buffer);
    int? ReadRawInt32(long address);
    bool WriteRawInt32(long address, int raw);
    List<GameMemory.Region> EnumerateRegions(bool includeImage);
}
