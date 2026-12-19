namespace LiveResults.Model;

// The client's MySQL layer is not part of the check: only what the IOF parser calls.
public delegate void LogMessageDelegate(string msg);

public static class EmmaMysqlClient
{
    public static int GetIdForSourceIdInCompetition(int compId, string sourceId) => 0;
}
