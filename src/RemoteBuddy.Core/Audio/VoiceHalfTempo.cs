namespace RemoteBuddy.Core.Audio;

// WSOLA on one decoded frame. Pin the first and last grains to the source
// boundaries so adjacent frames join at the original waveform boundary.
public static class VoiceHalfTempo
{
    public static void Stretch(ReadOnlySpan<short> input, Span<short> output)
    {
        int length = input.Length;
        if (output.Length != 2 * length) throw new ArgumentException("Expected double-length output");
        if (length < 4)
        {
            input.CopyTo(output);
            input.CopyTo(output[length..]);
            return;
        }
        int grain = Math.Min(256, length);
        int hop = grain / 2;
        input[..grain].CopyTo(output);
        int previous = 0;
        while (previous + grain < output.Length)
        {
            int position = Math.Min(previous + hop, output.Length - grain);
            int overlap = previous + grain - position;
            int target = position * (length - grain) / (output.Length - grain);
            int best = target;
            double bestScore = double.NegativeInfinity;
            if (position + grain < output.Length)
            {
                for (int candidate = Math.Max(0, target - 80); candidate <= Math.Min(length - grain, target + 80); candidate++)
                {
                    double product = 0, energy = 1;
                    for (int i = 0; i < overlap; i += 2)
                    {
                        double sample = input[candidate + i];
                        product += sample * output[position + i];
                        energy += sample * sample;
                    }
                    double score = product / Math.Sqrt(energy);
                    if (score > bestScore) { bestScore = score; best = candidate; }
                }
            }
            for (int i = 0; i < overlap; i++)
                output[position+i] = (short)((output[position+i]*(overlap-i) + input[best+i]*i)/overlap);
            input.Slice(best+overlap,grain-overlap).CopyTo(output[(position+overlap)..]);
            previous = position;
        }
    }
}
