namespace M12.User.DDK;

/// <summary>
/// The registry: which driver for which device. It is C#, compiled into the
/// device manager - a file on the disk that says which program gets which
/// hardware would be a way to more rights. A row only proposes: the kernel
/// decides every assignment (DEV_ASSIGN).
/// </summary>
public sealed class DriverTable
{
    private readonly DriverEntry[] rows;

    public DriverTable(DriverEntry[] rows)
    {
        this.rows = rows;
    }

    public int Count { get { return rows.Length; } }

    public DriverEntry this[int i] { get { return rows[i]; } }

    /// <summary>The driver of a function, or null. The most exact match wins (an
    /// id, a class code, a subclass), between two of one strength the first row.</summary>
    public DriverEntry Find(int id, int classCode)
    {
        DriverEntry best = null;
        int strength = DriverMatch.None;
        foreach (DriverEntry e in rows)
        {
            int s = e.Match.Of(id, classCode);
            if (s > strength)
            {
                best = e;
                strength = s;
            }
        }
        return best;
    }

    /// <summary>What is wrong with the table, or null: two rows with one match (the
    /// second would never be used) or one name, a match no device can have, a row
    /// that names nothing to run, a limit below 1.</summary>
    public string Check()
    {
        for (int i = 0; i < rows.Length; i++)
        {
            DriverEntry e = rows[i];
            if (string.IsNullOrEmpty(e.Name))
                return "row " + i + " has no name";
            if (!e.Match.Valid())
                return e.Name + ": no device can match";
            if (e.Boot ? e.Service < 0 : e.Program.Length == 0)
                return e.Name + ": neither a program nor a service";
            if (e.Limit < 1)
                return e.Name + ": the limit is " + e.Limit;
            for (int j = 0; j < i; j++)
            {
                if (rows[j].Name == e.Name)
                    return e.Name + ": two rows with this name";
                if (rows[j].Match.Same(e.Match))
                    return e.Name + ": the same match as " + rows[j].Name;
            }
        }
        return null;
    }
}
