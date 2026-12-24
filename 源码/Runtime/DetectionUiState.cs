/// <summary>
/// Value-copied UI view of detection state. The capture thread publishes into
/// a lock-protected field; the UI reads a copy and never touches live slot
/// scratch arrays.
/// </summary>
struct DetectionUiState
{
    public int GoldSlotsPrev, MaxGoldSlots, TriggerBySignal;
    public int LastAvgMs, LastCapMs, LastFeedMs;
    public bool Occ0, Occ1, Occ2;
    public bool Gold0, Gold1, Gold2;
    public int GoldPx0, GoldPx1, GoldPx2;
    public int BluePx0, BluePx1, BluePx2;
    public int RedPx0, RedPx1, RedPx2;
    public int Arm0, Arm1, Arm2, Arm3, MarkCenterPx;
    public bool MarkShownFlag;

    public bool Occupied(int i)
    {
        return i == 0 ? Occ0 : i == 1 ? Occ1 : i == 2 ? Occ2 : false;
    }

    public bool Gold(int i)
    {
        return i == 0 ? Gold0 : i == 1 ? Gold1 : i == 2 ? Gold2 : false;
    }

    public int GoldPx(int i)
    {
        return i == 0 ? GoldPx0 : i == 1 ? GoldPx1 : i == 2 ? GoldPx2 : 0;
    }

    public int BluePx(int i)
    {
        return i == 0 ? BluePx0 : i == 1 ? BluePx1 : i == 2 ? BluePx2 : 0;
    }

    public int RedPx(int i)
    {
        return i == 0 ? RedPx0 : i == 1 ? RedPx1 : i == 2 ? RedPx2 : 0;
    }
}
