using System;

namespace SmaAudioSpace
{
    internal static class RouteTrackBlend
    {
        // Both offsets use the renderer's 1/8-second grid. Only the unpublished overlap is rewritten.
        internal static void MixAudio(float[] track, float[] source, int tick, int previousEnd, int sampleRate,
            bool continuousSource = false)
        {
            int start = tick * sampleRate / 8;
            int overlap = Math.Max(0, (previousEnd - tick) * sampleRate / 8);
            if (continuousSource && overlap > 1)
            {
                // The recording bed already has the same phase in each overlapping window.
                for (int i = 0; i < overlap; i++)
                {
                    double incoming = FadePosition((double)i / (overlap - 1));
                    track[start+i] = (float)((1-incoming)*track[start+i] + incoming*source[i]);
                }
            }
            else if (overlap > 1)
            {
                double inverseSpan = 1.0 / (overlap - 1);
                double oldEnergy = 0, newEnergy = 0, crossEnergy = 0;
                double peakGuard = 0;
                for (int i = 0; i < overlap; i++)
                {
                    double oldSample = track[start + i], newSample = source[i];
                    oldEnergy += oldSample * oldSample;
                    newEnergy += newSample * newSample;
                    crossEnergy += oldSample * newSample;

                    // A single conservative correction for the entire transition avoids clipping
                    // aligned peaks without gain pumping or slope changes at either boundary.
                    double incoming = FadePosition(i * inverseSpan), outgoing = 1 - incoming;
                    double product = outgoing * incoming;
                    double mixed = outgoing * oldSample + incoming * newSample;
                    double excess = mixed * mixed - (outgoing * outgoing + incoming * incoming);
                    if (excess > 0 && product > 0) peakGuard = Math.Max(peakGuard, excess / (2 * product));
                }
                double energy = Math.Sqrt(oldEnergy * newEnergy);
                double correlation = energy > 0 ? crossEnergy / energy : 0;
                // Positive correlation needs less compensation. Antiphase content must never
                // trigger an unbounded gain as a transition moves through cancellation.
                correlation = Math.Min(1, Math.Max(peakGuard, Math.Max(0, correlation)));
                for (int i = 0; i < overlap; i++)
                {
                    double incoming = FadePosition(i * inverseSpan), outgoing = 1 - incoming;
                    double power = outgoing * outgoing + incoming * incoming + 2 * correlation * outgoing * incoming;
                    track[start + i] = (float)((outgoing * track[start + i] + incoming * source[i]) / Math.Sqrt(power));
                }
            }
            else overlap = 0;

            Array.Copy(source, overlap, track, start + overlap, source.Length - overlap);
        }

        private static double FadePosition(double t)
        {
            return t * t * (3 - 2 * t);
        }
    }
}
