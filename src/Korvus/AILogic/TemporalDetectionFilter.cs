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

        private const double MaxTrackAgeMs = 300.0;
        private const float HighConfidenceInstantPass = 0.80f;
        private static readonly double TicksPerMs = Stopwatch.Frequency / 1000.0;

        private readonly List<TrackedCandidate> _tracks = new(24);
        private readonly Stack<TrackedCandidate> _trackPool = new(24);
        private readonly List<Prediction> _reusableConfirmed = new(24);
        private readonly HashSet<int> _reusableMatchedIndices = new();

        public List<Prediction> Filter(IReadOnlyList<Prediction> predictions, int minHitsRequired)
        {
            long now = Stopwatch.GetTimestamp();
            PruneStaleTracks(now);

            _reusableConfirmed.Clear();
            if (predictions.Count == 0)
                return _reusableConfirmed;

            if (minHitsRequired <= 1)
            {
                UpdateTracksWithoutFiltering(predictions, now);
                for (int i = 0; i < predictions.Count; i++)
                    _reusableConfirmed.Add(predictions[i]);
                return _reusableConfirmed;
            }

            _reusableMatchedIndices.Clear();

            for (int i = 0; i < predictions.Count; i++)
            {
                Prediction p = predictions[i];
                int bestTrackIdx = FindMatchingTrack(p, _reusableMatchedIndices);

                int hits;
                if (bestTrackIdx >= 0)
                {
                    var track = _tracks[bestTrackIdx];
                    track.Rect = p.Rectangle;
                    track.CenterX = p.ScreenCenterX;
                    track.CenterY = p.ScreenCenterY;
                    track.Hits = Math.Min(track.Hits + 1, 10);
                    track.LastSeenTicks = now;
                    _reusableMatchedIndices.Add(bestTrackIdx);
                    hits = track.Hits;
                }
                else
                {
                    var fresh = RentCandidate(p, hits: 1, now);
                    _tracks.Add(fresh);
                    _reusableMatchedIndices.Add(_tracks.Count - 1);
                    hits = 1;
                }

                if (hits >= minHitsRequired || p.Confidence >= HighConfidenceInstantPass)
                {
                    _reusableConfirmed.Add(p);
                }
            }

            return _reusableConfirmed;
        }

        public void Reset()
        {
            for (int i = 0; i < _tracks.Count; i++)
                _trackPool.Push(_tracks[i]);
            _tracks.Clear();
        }

        private TrackedCandidate RentCandidate(Prediction p, int hits, long now)
        {
            var c = _trackPool.Count > 0 ? _trackPool.Pop() : new TrackedCandidate();
            c.Rect = p.Rectangle;
            c.CenterX = p.ScreenCenterX;
            c.CenterY = p.ScreenCenterY;
            c.Hits = hits;
            c.LastSeenTicks = now;
            return c;
        }

        private void UpdateTracksWithoutFiltering(IReadOnlyList<Prediction> predictions, long now)
        {
            Reset();
            for (int i = 0; i < predictions.Count; i++)
            {
                _tracks.Add(RentCandidate(predictions[i], hits: 2, now));
            }
        }

        private void PruneStaleTracks(long now)
        {
            for (int i = _tracks.Count - 1; i >= 0; i--)
            {
                double ageMs = (now - _tracks[i].LastSeenTicks) / TicksPerMs;
                if (ageMs > MaxTrackAgeMs)
                {
                    _trackPool.Push(_tracks[i]);
                    _tracks.RemoveAt(i);
                }
            }
        }

        private int FindMatchingTrack(Prediction p, HashSet<int> usedIndices)
        {
            float boxSize = MathF.Sqrt(MathF.Max(1f, p.Rectangle.Width * p.Rectangle.Height));
            float maxDist = MathF.Max(85f, boxSize * 1.4f);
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
