using System.Diagnostics;
using System.Drawing;

namespace Korvus.AILogic
{
    internal sealed class TemporalDetectionFilter
    {
        private sealed class TrackedCandidate
        {
            public RectangleF Rect;
            public float CenterX;
            public float CenterY;
            public int Hits;
            public long LastSeenTicks;
        }

        private const double MaxTrackAgeMs = 220.0;
        private const float HighConfidenceInstantPass = 0.82f;
        private static readonly double TicksPerMs = Stopwatch.Frequency / 1000.0;

        private readonly List<TrackedCandidate> _tracks = new(24);

        public List<Prediction> Filter(IReadOnlyList<Prediction> predictions, int minHitsRequired)
        {
            long now = Stopwatch.GetTimestamp();
            PruneStaleTracks(now);

            if (predictions.Count == 0)
            {
                return new List<Prediction>(0);
            }

            if (minHitsRequired <= 1)
            {
                UpdateTracksWithoutFiltering(predictions, now);
                return new List<Prediction>(predictions);
            }

            var confirmed = new List<Prediction>(predictions.Count);
            var matchedTrackIndices = new HashSet<int>();

            for (int i = 0; i < predictions.Count; i++)
            {
                Prediction p = predictions[i];
                int bestTrackIdx = FindMatchingTrack(p, matchedTrackIndices);

                int hits;
                if (bestTrackIdx >= 0)
                {
                    var track = _tracks[bestTrackIdx];
                    track.Rect = p.Rectangle;
                    track.CenterX = p.ScreenCenterX;
                    track.CenterY = p.ScreenCenterY;
                    track.Hits = Math.Min(track.Hits + 1, 10);
                    track.LastSeenTicks = now;
                    matchedTrackIndices.Add(bestTrackIdx);
                    hits = track.Hits;
                }
                else
                {
                    _tracks.Add(new TrackedCandidate
                    {
                        Rect = p.Rectangle,
                        CenterX = p.ScreenCenterX,
                        CenterY = p.ScreenCenterY,
                        Hits = 1,
                        LastSeenTicks = now
                    });
                    matchedTrackIndices.Add(_tracks.Count - 1);
                    hits = 1;
                }

                if (hits >= minHitsRequired || p.Confidence >= HighConfidenceInstantPass)
                {
                    confirmed.Add(p);
                }
            }

            return confirmed;
        }

        public void Reset()
        {
            _tracks.Clear();
        }

        private void UpdateTracksWithoutFiltering(IReadOnlyList<Prediction> predictions, long now)
        {
            _tracks.Clear();
            for (int i = 0; i < predictions.Count; i++)
            {
                Prediction p = predictions[i];
                _tracks.Add(new TrackedCandidate
                {
                    Rect = p.Rectangle,
                    CenterX = p.ScreenCenterX,
                    CenterY = p.ScreenCenterY,
                    Hits = 2,
                    LastSeenTicks = now
                });
            }
        }

        private void PruneStaleTracks(long now)
        {
            for (int i = _tracks.Count - 1; i >= 0; i--)
            {
                double ageMs = (now - _tracks[i].LastSeenTicks) / TicksPerMs;
                if (ageMs > MaxTrackAgeMs)
                {
                    _tracks.RemoveAt(i);
                }
            }
        }

        private int FindMatchingTrack(Prediction p, HashSet<int> usedIndices)
        {
            float boxSize = MathF.Sqrt(MathF.Max(1f, p.Rectangle.Width * p.Rectangle.Height));
            float maxDist = MathF.Max(42f, boxSize * 0.9f);
            float maxDistSq = maxDist * maxDist;

            int bestIndex = -1;
            float bestDistSq = float.MaxValue;

            for (int i = 0; i < _tracks.Count; i++)
            {
                if (usedIndices.Contains(i))
                    continue;

                var t = _tracks[i];
                float dx = p.ScreenCenterX - t.CenterX;
                float dy = p.ScreenCenterY - t.CenterY;
                float distSq = (dx * dx) + (dy * dy);

                if (distSq <= maxDistSq && distSq < bestDistSq)
                {
                    bestDistSq = distSq;
                    bestIndex = i;
                }
            }

            return bestIndex;
        }
    }
}
