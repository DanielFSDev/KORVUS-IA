using System.Drawing;
using Microsoft.ML.OnnxRuntime.Tensors;
using Other;
using LogLevel = Other.LogManager.LogLevel;

namespace Korvus.AILogic
{
    internal static class PredictionFilter
    {
        private static readonly string[] IgnoredDistractionKeywords =
        {
            "animal", "statue", "estatua", "estátua", "dog", "cat", "bird", "deer",
            "horse", "cow", "npc", "civil", "civilian", "car_empty", "empty_car",
            "mannequin", "dummy", "prop", "ignore", "background", "vehicle_empty"
        };

        private static readonly string[] CompactTargetKeywords =
        {
            "head", "cabeca", "cabeça", "car", "carro", "veh", "driver", "passenger", "window", "occluded"
        };

        internal static bool IsIgnoredDistractionClass(string? className)
        {
            if (string.IsNullOrWhiteSpace(className))
                return false;

            string lower = className.Trim().ToLowerInvariant();
            for (int i = 0; i < IgnoredDistractionKeywords.Length; i++)
            {
                if (lower.Contains(IgnoredDistractionKeywords[i], StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        internal static bool IsCompactTargetClass(string? className)
        {
            if (string.IsNullOrWhiteSpace(className))
                return false;

            string lower = className.Trim().ToLowerInvariant();
            for (int i = 0; i < CompactTargetKeywords.Length; i++)
            {
                if (lower.Contains(CompactTargetKeywords[i], StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        internal static List<Prediction> CreatePredictions(
            Tensor<float> outputTensor,
            Rectangle detectionBox,
            int imageSize,
            int numDetections,
            int numClasses,
            IReadOnlyDictionary<int, string> modelClasses,
            float minConfidence,
            string selectedClass,
            float fovMinX,
            float fovMaxX,
            float fovMinY,
            float fovMaxY,
            float horizontalStretchFactor,
            bool applySmartFilter = true,
            bool maskWeaponZone = false,
            bool circularFov = true,
            bool maskThirdPersonSelf = false,
            List<Prediction>? reuseRawBuffer = null,
            List<Prediction>? reuseOutputBuffer = null,
            bool allowCloseRangeFullFrame = false)
        {
            int selectedClassId = ResolveSelectedClassId(modelClasses, selectedClass);
            if (selectedClassId == UnknownClassId)
            {
                if (!_unknownClassWarned)
                {
                    _unknownClassWarned = true;
                    LogManager.Log(LogLevel.Error, $"Classe de alvo '{selectedClass}' não existe no modelo; a mira não irá atirar nessa classe.", true, 8000);
                }
                return new List<Prediction>();
            }
            float stretch = Math.Clamp(horizontalStretchFactor, 1.0f, 2.0f);
            bool isStretched = stretch > 1.05f;

            float fovCenterX = (fovMinX + fovMaxX) * 0.5f;
            float fovCenterY = (fovMinY + fovMaxY) * 0.5f;
            float fovRadius = MathF.Max(1f, (fovMaxX - fovMinX) * 0.5f);
            float fovRadiusSq = fovRadius * fovRadius;

            float baseMinBoxWidth = MathF.Max(5f, imageSize * 0.015f);
            float minBoxWidth = isStretched
                ? MathF.Max(4f, baseMinBoxWidth / MathF.Min(stretch, 1.85f))
                : baseMinBoxWidth;
            float minBoxHeight = MathF.Max(8f, imageSize * 0.025f);
            float maxBoxWidth = imageSize * (isStretched ? 0.62f : 0.55f);
            float maxBoxHeight = imageSize * 0.90f;
            float closeRangeMaxWidth = imageSize * 0.94f;
            float closeRangeMaxHeight = imageSize * 1.02f;

            var rawPredictions = reuseRawBuffer ?? new List<Prediction>(32);
            rawPredictions.Clear();

            // Sharing the same list for raw and output would wipe the candidates when the output is cleared.
            if (reuseOutputBuffer != null && ReferenceEquals(reuseRawBuffer, reuseOutputBuffer))
                reuseOutputBuffer = null;

            // Fast contiguous Span path avoids 5+ multidimensional indexer stride calculations & bounds checks
            // per anchor (2,100–8,400 anchors/frame) and rejects ~99.5% of anchors on a single L1-cached read.
            ReadOnlySpan<float> flatSpan = outputTensor is DenseTensor<float> dense
                ? dense.Buffer.Span
                : ReadOnlySpan<float>.Empty;
            int requiredLen = (4 + numClasses) * numDetections;
            bool useFlatSpan = !flatSpan.IsEmpty && flatSpan.Length >= requiredLen;

            int row0 = 0;
            int row1 = numDetections;
            int row2 = numDetections * 2;
            int row3 = numDetections * 3;
            int row4 = numDetections * 4;

            // Precompute ignored-class flags once per frame when multi-class Best Confidence is used.
            Span<bool> ignoredClassFlags = numClasses <= 64 ? stackalloc bool[numClasses] : new bool[numClasses];
            if (numClasses > 1 && selectedClassId == -1)
            {
                for (int c = 0; c < numClasses; c++)
                {
                    ignoredClassFlags[c] = modelClasses.TryGetValue(c, out string? cname) && IsIgnoredDistractionClass(cname);
                }
            }

            int selectedRowOffset = selectedClassId >= 0 ? (4 + selectedClassId) * numDetections : row4;

            for (int i = 0; i < numDetections; i++)
            {
                int bestClassId = 0;
                float bestConfidence = 0f;

                if (useFlatSpan)
                {
                    if (numClasses == 1)
                    {
                        bestConfidence = flatSpan[row4 + i];
                    }
                    else if (selectedClassId >= 0)
                    {
                        bestConfidence = flatSpan[selectedRowOffset + i];
                        bestClassId = selectedClassId;
                    }
                    else
                    {
                        for (int classId = 0; classId < numClasses; classId++)
                        {
                            if (ignoredClassFlags[classId])
                                continue;

                            float classConfidence = flatSpan[((4 + classId) * numDetections) + i];
                            if (classConfidence > bestConfidence)
                            {
                                bestConfidence = classConfidence;
                                bestClassId = classId;
                            }
                        }
                    }
                }
                else
                {
                    if (numClasses == 1)
                    {
                        bestConfidence = outputTensor[0, 4, i];
                    }
                    else if (selectedClassId >= 0)
                    {
                        bestConfidence = outputTensor[0, 4 + selectedClassId, i];
                        bestClassId = selectedClassId;
                    }
                    else
                    {
                        for (int classId = 0; classId < numClasses; classId++)
                        {
                            if (ignoredClassFlags[classId])
                                continue;

                            float classConfidence = outputTensor[0, 4 + classId, i];
                            if (classConfidence > bestConfidence)
                            {
                                bestConfidence = classConfidence;
                                bestClassId = classId;
                            }
                        }
                    }
                }

                if (bestConfidence < minConfidence) continue;

                float xCenter;
                float yCenter;
                float width;
                float height;
                if (useFlatSpan)
                {
                    xCenter = flatSpan[row0 + i];
                    yCenter = flatSpan[row1 + i];
                    width = flatSpan[row2 + i];
                    height = flatSpan[row3 + i];
                }
                else
                {
                    xCenter = outputTensor[0, 0, i];
                    yCenter = outputTensor[0, 1, i];
                    width = outputTensor[0, 2, i];
                    height = outputTensor[0, 3, i];
                }

                if (width <= 0f || height <= 0f) continue;

                string resolvedClassName = modelClasses.GetValueOrDefault(bestClassId, $"Class_{bestClassId}");
                if (selectedClassId == -1 && IsIgnoredDistractionClass(resolvedClassName))
                    continue;

                float xMin = xCenter - width / 2;
                float yMin = yCenter - height / 2;
                float xMax = xCenter + width / 2;
                float yMax = yCenter + height / 2;

                bool touchesVerticalEdge = yMin <= 6f || yMax >= imageSize - 6f;
                bool isCloseRangeBox = height >= imageSize * 0.45f ||
                                       (height >= imageSize * 0.36f && touchesVerticalEdge);

                if (circularFov)
                {
                    if (isCloseRangeBox)
                    {
                        // Point-blank enemies can cover the crosshair while their geometric center lies outside a small FOV.
                        float nearestX = Math.Clamp(fovCenterX, xMin, xMax);
                        float nearestY = Math.Clamp(fovCenterY, yMin, yMax);
                        float dxNear = nearestX - fovCenterX;
                        float dyNear = nearestY - fovCenterY;
                        if ((dxNear * dxNear) + (dyNear * dyNear) > fovRadiusSq) continue;
                    }
                    else
                    {
                        float dxFov = xCenter - fovCenterX;
                        float dyFov = yCenter - fovCenterY;
                        if ((dxFov * dxFov) + (dyFov * dyFov) > fovRadiusSq) continue;
                    }
                }
                else
                {
                    if (isCloseRangeBox)
                    {
                        if (xMax < fovMinX || xMin > fovMaxX || yMax < fovMinY || yMin > fovMaxY) continue;
                    }
                    else
                    {
                        if (xCenter < fovMinX || xCenter > fovMaxX || yCenter < fovMinY || yCenter > fovMaxY) continue;
                    }
                }

                if (applySmartFilter)
                {
                    bool compactClass = IsCompactTargetClass(resolvedClassName);
                    bool closePermissive = isCloseRangeBox || allowCloseRangeFullFrame;
                    float effMinW = compactClass ? MathF.Max(4f, imageSize * 0.010f) : minBoxWidth;
                    float effMinH = compactClass ? MathF.Max(5f, imageSize * 0.014f) : minBoxHeight;
                    float effMaxW = closePermissive ? closeRangeMaxWidth : maxBoxWidth;
                    float effMaxH = closePermissive ? closeRangeMaxHeight : maxBoxHeight;
                    float baseMaxAspect = compactClass
                        ? 1.85f
                        : (closePermissive ? (touchesVerticalEdge ? 1.65f : 1.40f) : 1.20f);
                    float maxAspect = isStretched
                        ? baseMaxAspect * MathF.Min(1.22f, 1.0f + ((stretch - 1.0f) * 0.25f))
                        : baseMaxAspect;
                    float baseMinAspect = compactClass ? 0.22f : 0.20f;
                    float minAspect = isStretched
                        ? MathF.Max(0.11f, baseMinAspect / MathF.Min(stretch, 1.85f))
                        : baseMinAspect;

                    if (width < effMinW || height < effMinH) continue;
                    if (width > effMaxW || height > effMaxH) continue;

                    float aspectRatio = width / height;
                    if (aspectRatio > maxAspect || aspectRatio < minAspect) continue;

                    // Caixas largas/quadradas (ex.: props como betoneira, caixas, barris) em modelos
                    // full-body exigem confiança maior — mas não penaliza inimigos colados ocupando grande parte do frame.
                    float bulkyAspectThreshold = isStretched ? 1.02f : 0.92f;
                    if (!compactClass && !closePermissive && aspectRatio > bulkyAspectThreshold)
                    {
                        float bulkyMinConfidence = MathF.Min(0.95f, minConfidence + 0.05f);
                        if (bestConfidence < bulkyMinConfidence) continue;
                    }
                }

                if (maskWeaponZone)
                {
                    // Never mask a tall close-range enemy on the right side as a viewmodel weapon.
                    bool inBottomRightWeaponZone = !isCloseRangeBox
                                                   && width < imageSize * 0.42f
                                                   && height < imageSize * 0.52f
                                                   && xCenter > imageSize * 0.56f
                                                   && yCenter > imageSize * 0.58f
                                                   && yMax > imageSize * 0.80f;
                    if (inBottomRightWeaponZone) continue;
                }

                if (maskThirdPersonSelf)
                {
                    // Own 3P shoulder stays in the lower-left corner; a point-blank enemy reaching the upper third is kept.
                    bool inBottomLeftSelfZone = xCenter < imageSize * 0.36f
                                                && yCenter > imageSize * 0.58f
                                                && yMax > imageSize * 0.84f
                                                && yMin >= imageSize * 0.30f;
                    if (inBottomLeftSelfZone) continue;
                }

                rawPredictions.Add(new Prediction
                {
                    Rectangle = new RectangleF(xMin, yMin, width, height),
                    Confidence = bestConfidence,
                    ClassId = bestClassId,
                    ClassName = resolvedClassName,
                    CenterXTranslated = xCenter / imageSize,
                    CenterYTranslated = yCenter / imageSize,
                    ScreenCenterX = detectionBox.Left + xCenter,
                    ScreenCenterY = detectionBox.Top + yCenter
                });
            }

            if (rawPredictions.Count <= 1)
            {
                if (reuseOutputBuffer != null)
                {
                    reuseOutputBuffer.Clear();
                    if (rawPredictions.Count == 1)
                        reuseOutputBuffer.Add(rawPredictions[0]);
                    return reuseOutputBuffer;
                }
                return rawPredictions;
            }

            return ApplyNonMaxSuppression(rawPredictions, iouThreshold: 0.45f, maxDetections: 24, reuseOutputBuffer);
        }

        internal static List<Prediction> ApplyNonMaxSuppression(
            List<Prediction> candidates,
            float iouThreshold,
            int maxDetections,
            List<Prediction>? reuseOutputBuffer = null)
        {
            candidates.Sort((a, b) => b.Confidence.CompareTo(a.Confidence));

            var kept = reuseOutputBuffer ?? new List<Prediction>(Math.Min(candidates.Count, maxDetections));
            kept.Clear();
            for (int i = 0; i < candidates.Count; i++)
            {
                Prediction candidate = candidates[i];
                bool overlapped = false;
                for (int j = 0; j < kept.Count; j++)
                {
                    if (ComputeIoU(candidate.Rectangle, kept[j].Rectangle) > iouThreshold)
                    {
                        overlapped = true;
                        break;
                    }
                }

                if (!overlapped)
                {
                    kept.Add(candidate);
                    if (kept.Count >= maxDetections)
                        break;
                }
            }

            return kept;
        }

        internal static float ComputeIoU(RectangleF a, RectangleF b)
        {
            float interLeft = MathF.Max(a.Left, b.Left);
            float interTop = MathF.Max(a.Top, b.Top);
            float interRight = MathF.Min(a.Right, b.Right);
            float interBottom = MathF.Min(a.Bottom, b.Bottom);

            float interW = interRight - interLeft;
            float interH = interBottom - interTop;
            if (interW <= 0f || interH <= 0f)
                return 0f;

            float interArea = interW * interH;
            float unionArea = (a.Width * a.Height) + (b.Width * b.Height) - interArea;
            return unionArea > 0f ? interArea / unionArea : 0f;
        }

        internal static int ResolveSelectedClassId(IReadOnlyDictionary<int, string> modelClasses, string selectedClass)
        {
            if (selectedClass == "Best Confidence")
            {
                return BestConfidenceClassId;
            }

            foreach (var (classId, className) in modelClasses)
            {
                if (className == selectedClass)
                {
                    return classId;
                }
            }

            return UnknownClassId;
        }

        private const int BestConfidenceClassId = -1;
        private const int UnknownClassId = -2;
        private static bool _unknownClassWarned;
    }
}
