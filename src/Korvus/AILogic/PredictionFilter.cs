using System.Drawing;
using Microsoft.ML.OnnxRuntime.Tensors;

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
            bool applySmartFilter = true,
            bool maskWeaponZone = false,
            bool circularFov = true,
            bool maskThirdPersonSelf = false,
            List<Prediction>? reuseRawBuffer = null,
            List<Prediction>? reuseOutputBuffer = null)
        {
            int selectedClassId = ResolveSelectedClassId(modelClasses, selectedClass);

            float fovCenterX = (fovMinX + fovMaxX) * 0.5f;
            float fovCenterY = (fovMinY + fovMaxY) * 0.5f;
            float fovRadius = MathF.Max(1f, (fovMaxX - fovMinX) * 0.5f);
            float fovRadiusSq = fovRadius * fovRadius;

            float minBoxWidth = MathF.Max(5f, imageSize * 0.015f);
            float minBoxHeight = MathF.Max(8f, imageSize * 0.025f);
            float maxBoxWidth = imageSize * 0.55f;
            float maxBoxHeight = imageSize * 0.90f;

            var rawPredictions = reuseRawBuffer ?? new List<Prediction>(32);
            rawPredictions.Clear();

            for (int i = 0; i < numDetections; i++)
            {
                float xCenter = outputTensor[0, 0, i];
                float yCenter = outputTensor[0, 1, i];
                float width = outputTensor[0, 2, i];
                float height = outputTensor[0, 3, i];

                if (width <= 0f || height <= 0f) continue;

                int bestClassId = 0;
                float bestConfidence = 0f;

                if (numClasses == 1)
                {
                    bestConfidence = outputTensor[0, 4, i];
                }
                else
                {
                    if (selectedClassId == -1)
                    {
                        for (int classId = 0; classId < numClasses; classId++)
                        {
                            if (modelClasses.TryGetValue(classId, out string? candidateName) &&
                                IsIgnoredDistractionClass(candidateName))
                            {
                                continue;
                            }

                            float classConfidence = outputTensor[0, 4 + classId, i];
                            if (classConfidence > bestConfidence)
                            {
                                bestConfidence = classConfidence;
                                bestClassId = classId;
                            }
                        }
                    }
                    else
                    {
                        bestConfidence = outputTensor[0, 4 + selectedClassId, i];
                        bestClassId = selectedClassId;
                    }
                }

                if (bestConfidence < minConfidence) continue;

                string resolvedClassName = modelClasses.GetValueOrDefault(bestClassId, $"Class_{bestClassId}");
                if (selectedClassId == -1 && IsIgnoredDistractionClass(resolvedClassName))
                    continue;

                float xMin = xCenter - width / 2;
                float yMin = yCenter - height / 2;
                float xMax = xCenter + width / 2;
                float yMax = yCenter + height / 2;

                if (circularFov)
                {
                    float dxFov = xCenter - fovCenterX;
                    float dyFov = yCenter - fovCenterY;
                    if ((dxFov * dxFov) + (dyFov * dyFov) > fovRadiusSq) continue;
                }
                else
                {
                    if (xCenter < fovMinX || xCenter > fovMaxX || yCenter < fovMinY || yCenter > fovMaxY) continue;
                }

                if (applySmartFilter)
                {
                    bool compactClass = IsCompactTargetClass(resolvedClassName);
                    float effMinW = compactClass ? MathF.Max(4f, imageSize * 0.010f) : minBoxWidth;
                    float effMinH = compactClass ? MathF.Max(5f, imageSize * 0.014f) : minBoxHeight;
                    float maxAspect = compactClass ? 1.85f : 1.20f;
                    float minAspect = compactClass ? 0.22f : 0.20f;

                    if (width < effMinW || height < effMinH) continue;
                    if (width > maxBoxWidth || height > maxBoxHeight) continue;

                    float aspectRatio = width / height;
                    if (aspectRatio > maxAspect || aspectRatio < minAspect) continue;

                    // Caixas largas/quadradas (ex.: props como betoneira, caixas, barris) em modelos
                    // full-body exigem confiança maior para reduzir falsos positivos.
                    if (!compactClass && aspectRatio > 0.92f)
                    {
                        float bulkyMinConfidence = MathF.Min(0.95f, minConfidence + 0.05f);
                        if (bestConfidence < bulkyMinConfidence) continue;
                    }
                }

                if (maskWeaponZone)
                {
                    bool inBottomRightWeaponZone = xCenter > imageSize * 0.56f
                                                   && yCenter > imageSize * 0.58f
                                                   && yMax > imageSize * 0.80f;
                    if (inBottomRightWeaponZone) continue;
                }

                if (maskThirdPersonSelf)
                {
                    bool inBottomLeftSelfZone = xCenter < imageSize * 0.36f
                                                && yCenter > imageSize * 0.58f
                                                && yMax > imageSize * 0.84f;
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
                return -1;
            }

            foreach (var (classId, className) in modelClasses)
            {
                if (className == selectedClass)
                {
                    return classId;
                }
            }

            return -1;
        }
    }
}
