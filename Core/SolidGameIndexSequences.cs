using System.Buffers.Binary;
using System.Numerics;
using System.Reflection;
using ZstdSharp.Unsafe;

namespace Nexus.Pc;

// Zstandard RFC 8878 §3.1.1.3.2. Get the same FSE decode tables as the
// package decoder, then inspect lengths and offsets without storing matches.
internal sealed unsafe class SolidGameIndexSequences : IDisposable
{
    unsafe delegate nuint ParseTables(ZSTD_DCtx_s* context, int* count, void* data, nuint length);
    // This is the only internal entry point used from the pinned ZstdSharp.Port 0.8.8.
    // ZSTD_decodeSeqHeaders checks symbol distributions before producing the tables.
    static readonly ParseTables Tables = typeof(Methods)
        .GetMethod("ZSTD_decodeSeqHeaders", BindingFlags.Static | BindingFlags.NonPublic)!
        .CreateDelegate<ParseTables>();
    ZSTD_DCtx_s* context = Methods.ZSTD_createDCtx();
    readonly uint[] repeats = new uint[3];

    public SolidGameIndexSequences()
    {
        if (context == null) throw new OutOfMemoryException();
        Reset();
    }

    static void Valid(bool ok) { if (!ok) throw new InvalidDataException("Invalid Zstandard sequence data."); }
    public void Reset()
    {
        Valid(!Methods.ZSTD_isError(Methods.ZSTD_decompressBegin(context)));
        repeats[0] = 1; repeats[1] = 4; repeats[2] = 8;
    }
    public void Dispose() { Methods.ZSTD_freeDCtx(context); context = null; }

    ref struct Bits
    {
        readonly ReadOnlySpan<byte> data;
        int position;
        public Bits(ReadOnlySpan<byte> source)
        {
            Valid(source.Length > 0 && source[^1] != 0);
            data = source;
            position = (data.Length - 1) * 8 + BitOperations.Log2(data[^1]);
        }
        public int Remaining => position;
        public uint Read(int length)
        {
            Valid(length <= position && length is >=0 and <=31);
            if (length == 0) return 0;
            position -= length;
            int at = position >> 3;
            ulong word;
            if (data.Length - at >= 8) word = BinaryPrimitives.ReadUInt64LittleEndian(data[at..]);
            else {
                word = 0;
                for (int i = data.Length - 1; i >= at; i--) word = (word << 8) | data[i];
            }
            return (uint)((word >> (position & 7)) & ((1UL << length) - 1));
        }
    }
    static uint Initial(ZSTD_seqSymbol* table, ref Bits bits)
    {
        Valid(table != null);
        int width = (int)((ZSTD_seqSymbol_header*)table)->tableLog;
        Valid(width is >=0 and <= 9);
        return bits.Read(width);
    }
    public void Trace(ReadOnlySpan<byte> sequenceSection, Action<int,int,uint> accept)
    {
        fixed (byte* start = sequenceSection) {
            int count;
            nuint consumed = Tables(context, &count, start, (nuint)sequenceSection.Length);
            Valid(!Methods.ZSTD_isError(consumed) && consumed <= (nuint)sequenceSection.Length);
            if (count == 0) { Valid(consumed == (nuint)sequenceSection.Length); return; }
            Valid(count > 0 && count <= 131072 / 3);
            context->fseEntropy = 1;
            var bits = new Bits(sequenceSection[(int)consumed..]);
            var lt = context->LLTptr; var ot = context->OFTptr; var mt = context->MLTptr;
            uint ls = Initial(lt,ref bits), os = Initial(ot,ref bits), ms = Initial(mt,ref bits);
            for (int i = 0; i < count; i++) {
                var literal = lt[ls+1]; var offset = ot[os+1]; var match = mt[ms+1];
                uint distance;
                if (offset.nbAdditionalBits > 1) {
                    distance = checked(offset.baseValue + bits.Read(offset.nbAdditionalBits));
                    repeats[2] = repeats[1]; repeats[1] = repeats[0]; repeats[0] = distance;
                } else if (offset.nbAdditionalBits == 0) {
                    distance = repeats[literal.baseValue == 0 ? 1 : 0];
                    if (literal.baseValue == 0) repeats[1] = repeats[0];
                    repeats[0] = distance;
                } else {
                    uint item = offset.baseValue + (literal.baseValue == 0 ? 1u : 0u) + bits.Read(1);
                    Valid(item is >=1 and <=3);
                    distance = item == 3 ? repeats[0] - 1 : repeats[item];
                    if (item != 1) repeats[2] = repeats[1];
                    repeats[1] = repeats[0]; repeats[0] = distance;
                }
                Valid(distance > 0);
                int ml = checked((int)(match.baseValue + bits.Read(match.nbAdditionalBits)));
                int ll = checked((int)(literal.baseValue + bits.Read(literal.nbAdditionalBits)));
                accept(ll,ml,distance);
                if (i+1 != count) {
                    ls = literal.nextState + bits.Read(literal.nbBits);
                    ms = match.nextState + bits.Read(match.nbBits);
                    os = offset.nextState + bits.Read(offset.nbBits);
                }
            }
            Valid(bits.Remaining == 0);
        }
    }
}
