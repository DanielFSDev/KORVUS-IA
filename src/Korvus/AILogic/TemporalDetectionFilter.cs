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
            public float AspectRatio;
            public float Area;
            public int Hits;
            public long LastSeenTicks;
        }

        private const double MaxTrackAgeMs = 300.0;
        private const float HighConfidenceInstantPass = 0.80f;
        private const float StabilityBypassConfidence = 0.88f;
        private const float MaxSingleFrameAspectRatioJump = 1.85f;
        private const float MaxSingleFrameAreaJump = 3.20f;
        private static readonly double TicksPerMs = Stopwatch.Frequency / 1000.0;

        private readonly List<TrackedCandidate> _tracks = new(24);
        private readonly Stack<TrackedCandidate> _trackPool = new(24);
        private readonly List<Prediction> _reusableConfirmed = new(24);
        private readonly HashSet<int> _reusableMatchedIndices = new();

        public List<Prediction> Filter(
            IReadOnlyList<Prediction> predictions,
            int minHitsRequired,
            bool enableProportionStabilityFilter = false)
        {
            long now = Stopwatch.GetTimestamp();
            PruneStaleTracks(now);

            _reusableConfirmed.Clear();
            if (predictions.Count == 0)
                return new List<Prediction>(_reusableConfirmed);

            if (minHitsRequired <= 1)
            {
                if (!enableProportionStabilityFilter)
                {
                    UpdateTracksWithoutFiltering(predictions, now);
                    for (int i = 0; i < predictions.Count; i++)
                        _reusableConfirmed.Add(predictions[i]);
                    return new List<Prediction>(_reusableConfirmed);
                }

                // Still validate abrupt 1-frame proportion/area glitches against active tracks (#49).
                _reusableMatchedIndices.Clear();
                for (int i = 0; i < predictions.Count; i++)
                {
                    Prediction p = predictions[i];
                    int bestTrackIdx = FindMatchingTrack(p, _reusableMatchedIndices);
                    if (bestTrackIdx >= 0)
                    {
                        var track = _tracks[bestTrackIdx];
                        if (IsAbruptGeometryGlitch(track, p))
                        {
                            _reusableMatchedIndices.Add(bestTrackIdx);
                            continue;
                        }
                        UpdateTrack(track, p, now);
                        _reusableMatchedIndices.Add(bestTrackIdx);
                    }
                    else
                    {
                        _tracks.Add(RentCandidate(p, hits: 2, now));
                        _reusableMatchedIndices.Add(_tracks.Count - 1);
                    }
                    _reusableConfirmed.Add(p);
                }
                return new List<Prediction>(_reusableConfirmed);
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
                    if (enableProportionStabilityFilter && IsAbruptGeometryGlitch(track, p))
                    {
                        // Reject single-frame flash/smoke glitch without corrupting the track's baseline geometry.
                        _reusableMatchedIndices.Add(bestTrackIdx);
                        continue;
                    }
                    UpdateTrack(track, p, now);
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

        private static bool IsAbruptGeometryGlitch(TrackedCandidate track, Prediction candidate)
        {
            if (track.Hits < 2 || candidate.Confidence >= StabilityBypassConfidence)
                return false;

            float w = MathF.Max(1f, candidate.Rectangle.Width);
            float h = MathF.Max(1f, candidate.Rectangle.Height);
            float ar = w / h;
            float area = w * h;

            if (track.AspectRatio > 0.01f)
            {
                float arRatio = ar > track.AspectRatio ? ar / track.AspectRatio : track.AspectRatio / ar;
                if (arRatio > MaxSingleFrameAspectRatioJump)
                    return true;
            }

            if (track.Area > 1f)
            {
                float areaRatio = area > track.Area ? area / track.Area : track.Area / area;
                if (areaRatio > MaxSingleFrameAreaJump)
                    return true;
            }

            return false;
        }

        private static void UpdateTrack(TrackedCandidate track, Prediction p, long now)
        {
            float w = MathF.Max(1f, p.Rectangle.Width);
            float h = MathF.Max(1f, p.Rectangle.Height);
            track.Rect = p.Rectangle;
            track.CenterX = p.ScreenCenterX;
            track.CenterY = p.ScreenCenterY;
            track.AspectRatio = w / h;
            track.Area = w * h;
            track.Hits++;
            track.LastSeenTicks = now;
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
            float w = MathF.Max(1f, p.Rectangle.Width);
            float h = MathF.Max(1f, p.Rectangle.Height);
            c.Rect = p.Rectangle;
            c.CenterX = p.ScreenCenterX;
            c.CenterY = p.ScreenCenterY;
            c.AspectRatio = w / h;
            c.Area = w * h;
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
