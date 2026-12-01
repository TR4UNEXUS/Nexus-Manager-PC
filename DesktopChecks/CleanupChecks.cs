using Nexus.Desktop;

internal static class CleanupChecks
{
    public static void Run()
    {
        string id = new('a', 32), title = "0100000000010000";
        string header = $"NXCLEAN1\t{id}\nS\tSD\tOK\n";
        string rows = string.Concat(Enumerable.Range(0, 9).Select(i =>
            $"I\tSD\t{i+1:x32}\t{title}\t1048576\tSample game ®\n"));
        string tail = $"S\tUSB\t0x00001759\nS\tNAND\tOK\nS\tTickets\tOK\nI\tTickets\t{title}{new string('0',16)}\t{title}\t0\tSample game (update)\n";
        var scan = CleanupInventory.Parse(header + rows + tail, id);
        if (scan.Rows.Count != 10 || scan.Unchecked.Count != 1 || !scan.Rows[9].Ticket ||
            !scan.Selection([scan.Rows[9], scan.Rows[0], scan.Rows[8]]).SequenceEqual(new byte[]{1,3}))
            throw new Exception("Wrong cleanup identity, storage status or selection bitmap.");
        static void Reject<T>(Action action) where T : Exception
        {
            try { action(); } catch(T) { return; }
            throw new Exception("Cleanup validation accepted invalid data.");
        }
        Reject<InvalidDataException>(() => CleanupInventory.Parse(header + rows, id));
        Reject<InvalidDataException>(() => CleanupInventory.Parse(header + rows + rows + tail, id));
        Reject<InvalidDataException>(() => CleanupInventory.Parse(header + rows + tail.Replace("S\tNAND", $"I\tUSB\t{1:x32}\t{title}\t1\tBad row\nS\tNAND"), id));
        Reject<InvalidDataException>(() => CleanupInventory.Parse(header + rows + tail, new string('b',32)));
        Reject<IOException>(() => scan.Selection([scan.Rows[0] with { Bytes=0 }]));
        Reject<InvalidOperationException>(() => scan.Selection([]));
        Console.WriteLine("Cleanup scan coverage, partial storage, duplicate rows, selection identity and multi-byte masks passed.");
    }
}
