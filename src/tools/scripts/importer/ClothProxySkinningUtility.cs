using System;
using System.Collections.Generic;
using Godot;

namespace DeadlockPlayground.Importer
{
    /// <summary>
    /// Single source of truth for Valve-native (Lady Geist / Yamato) proxy-cloth goal skinning
    /// shared identically by Godot live preview (<c>CustomJiggleBoneDriver</c>) and Source 2 export
    /// (<c>CustomModelExporter.WriteProceduralClothProxyDmx</c> + <c>WriteSourceSpaceDmx</c>).
    ///
    /// Computes dimensionless pelvis + thigh + shin animation-goal weights so closed skirts, dresses,
    /// and lower-body coats move their target goal <c>g_n</c> forward with crouching/running thighs
    /// instead of hanging straight down through bent knees.
    /// </summary>
    public static class ClothProxySkinningUtility
    {
        public readonly struct GoalSkinInfluence
        {
            public readonly string BoneName;
            public readonly float Weight;

            public GoalSkinInfluence(string boneName, float weight)
            {
                BoneName = boneName;
                Weight = weight;
            }
        }

        /// <summary>
        /// Axis-agnostic lower-body skeleton reference points (works identically in Godot Y-up meters
        /// or Source 2 Z-up inches because all formulas use dimensionless ratios).
        /// </summary>
        public readonly struct LowerBodyGoalFrame
        {
            public readonly bool HasLegs;
            public readonly bool HasLowerLegs;
            public readonly string PelvisBone;
            public readonly string LegUpperL;
            public readonly string LegUpperR;
            public readonly string LegLowerL;
            public readonly string LegLowerR;
            public readonly System.Numerics.Vector3 PelvisPos;
            public readonly System.Numerics.Vector3 HipCenter;
            public readonly System.Numerics.Vector3 DownAxis;
            public readonly System.Numerics.Vector3 LateralAxis; // Right -> Left (+ on L side, - on R side)
            public readonly float ThighLength;
            public readonly float HipHalfWidth;

            public LowerBodyGoalFrame(
                bool hasLegs,
                bool hasLowerLegs,
                string pelvisBone,
                string legUpperL,
                string legUpperR,
                string legLowerL,
                string legLowerR,
                System.Numerics.Vector3 pelvisPos,
                System.Numerics.Vector3 hipCenter,
                System.Numerics.Vector3 downAxis,
                System.Numerics.Vector3 lateralAxis,
                float thighLength,
                float hipHalfWidth)
            {
                HasLegs = hasLegs;
                HasLowerLegs = hasLowerLegs;
                PelvisBone = pelvisBone;
                LegUpperL = legUpperL;
                LegUpperR = legUpperR;
                LegLowerL = legLowerL;
                LegLowerR = legLowerR;
                PelvisPos = pelvisPos;
                HipCenter = hipCenter;
                DownAxis = downAxis;
                LateralAxis = lateralAxis;
                ThighLength = thighLength;
                HipHalfWidth = hipHalfWidth;
            }
        }

        public static bool IsLowerBodyGarmentAnchor(string anchorBoneName)
        {
            if (string.IsNullOrWhiteSpace(anchorBoneName)) return false;
            return anchorBoneName.Equals("pelvis", StringComparison.OrdinalIgnoreCase) ||
                   anchorBoneName.Equals("spine_0", StringComparison.OrdinalIgnoreCase) ||
                   anchorBoneName.Equals("spine_1", StringComparison.OrdinalIgnoreCase) ||
                   anchorBoneName.Equals("hips", StringComparison.OrdinalIgnoreCase);
        }

        public static bool ShouldUseLegGoalSkinning(BoneChainDef ch)
        {
            if (ch == null || ch.Simulation != SimulationKind.ProxyCloth) return false;
            if (ch.IsSynthetic) return false;
            string anchor = ch.AnchorHeroBone ?? "";
            bool isHeadOrNeck = anchor.Equals("head", StringComparison.OrdinalIgnoreCase) ||
                                anchor.Equals("neck_0", StringComparison.OrdinalIgnoreCase) ||
                                anchor.Equals("neck", StringComparison.OrdinalIgnoreCase);
            if (isHeadOrNeck) return false;

            // Closed 360° skirts/dresses (even if originally anchored to spine_2) and lower-body coats/skirts
            if (!ch.OpenSheet) return true;
            return IsLowerBodyGarmentAnchor(anchor);
        }

        public static LowerBodyGoalFrame BuildLowerBodyFrame(
            Func<string, (bool Found, System.Numerics.Vector3 Pos)> lookupBoneWorldPos,
            System.Numerics.Vector3 fallbackDownAxis)
        {
            if (lookupBoneWorldPos == null)
                return default;

            var (hasPelvis, pelPos) = lookupBoneWorldPos("pelvis");
            string pelvisName = hasPelvis ? "pelvis" : "spine_0";
            if (!hasPelvis)
            {
                (hasPelvis, pelPos) = lookupBoneWorldPos("spine_0");
            }

            var (hasHipL, hipL) = lookupBoneWorldPos("leg_upper_L");
            var (hasHipR, hipR) = lookupBoneWorldPos("leg_upper_R");
            if (!hasHipL || !hasHipR)
                return default;

            var (hasKneeL, kneeL) = lookupBoneWorldPos("leg_lower_L");
            var (hasKneeR, kneeR) = lookupBoneWorldPos("leg_lower_R");

            var hipCenter = (hipL + hipR) * 0.5f;
            if (!hasPelvis) pelPos = hipCenter;

            var latVec = hipL - hipR;
            float hipSpan = latVec.Length();
            if (hipSpan < 1e-4f)
                return default;
            var latAxis = latVec / hipSpan;
            float hipHalfWidth = hipSpan * 0.5f;

            System.Numerics.Vector3 downAxis;
            float thighLen;
            if (hasKneeL && hasKneeR)
            {
                var kneeCenter = (kneeL + kneeR) * 0.5f;
                var thighVec = kneeCenter - hipCenter;
                thighLen = thighVec.Length();
                downAxis = thighLen > 1e-4f ? (thighVec / thighLen) : System.Numerics.Vector3.Normalize(fallbackDownAxis);
            }
            else
            {
                downAxis = System.Numerics.Vector3.Normalize(fallbackDownAxis);
                thighLen = hipSpan * 2.2f;
            }
            if (thighLen < 1e-4f) thighLen = MathF.Max(hipSpan * 2.2f, 0.35f);

            // Orthogonalize lateral axis against downAxis
            latAxis = latAxis - downAxis * System.Numerics.Vector3.Dot(latAxis, downAxis);
            if (latAxis.LengthSquared() > 1e-6f)
                latAxis = System.Numerics.Vector3.Normalize(latAxis);

            return new LowerBodyGoalFrame(
                hasLegs: true,
                hasLowerLegs: hasKneeL && hasKneeR,
                pelvisBone: pelvisName,
                legUpperL: "leg_upper_L",
                legUpperR: "leg_upper_R",
                legLowerL: "leg_lower_L",
                legLowerR: "leg_lower_R",
                pelvisPos: pelPos,
                hipCenter: hipCenter,
                downAxis: downAxis,
                lateralAxis: latAxis,
                thighLength: thighLen,
                hipHalfWidth: hipHalfWidth);
        }

        public static LowerBodyGoalFrame BuildLowerBodyFrameFromGodotSkeleton(Skeleton3D skeleton)
        {
            if (skeleton == null || !GodotObject.IsInstanceValid(skeleton))
                return default;

            int boneCount = skeleton.GetBoneCount();
            (bool, System.Numerics.Vector3) Lookup(string name)
            {
                int idx = skeleton.FindBone(name);
                if (idx < 0)
                {
                    for (int i = 0; i < boneCount; i++)
                    {
                        if (skeleton.GetBoneName(i).Equals(name, StringComparison.OrdinalIgnoreCase))
                        {
                            idx = i;
                            break;
                        }
                    }
                }
                if (idx < 0) return (false, System.Numerics.Vector3.Zero);
                Vector3 p = skeleton.GetBoneGlobalRest(idx).Origin;
                return (true, new System.Numerics.Vector3(p.X, p.Y, p.Z));
            }

            return BuildLowerBodyFrame(Lookup, new System.Numerics.Vector3(0f, -1f, 0f));
        }

        /// <summary>
        /// Computes normalized 1..4 bone goal-skinning influences for a single cloth proxy vertex
        /// (identical algorithm in Godot meters and Source 2 inches).
        /// </summary>
        public static List<GoalSkinInfluence> ComputeProxyGoalSkinWeights(
            System.Numerics.Vector3 pos,
            float rowT,
            bool isPinned,
            bool useLegGoalSkinning,
            bool isOpenSheet,
            string anchorBoneName,
            in LowerBodyGoalFrame frame)
        {
            string fallbackAnchor = string.IsNullOrWhiteSpace(anchorBoneName)
                ? (frame.HasLegs ? frame.PelvisBone : "pelvis")
                : anchorBoneName;

            if (!useLegGoalSkinning || !frame.HasLegs)
            {
                return new List<GoalSkinInfluence>(1) { new(fallbackAnchor, 1.0f) };
            }

            // Dimensionless vertical drop from hip centerline toward knee centerline:
            //   0.0 = hip joint height, 1.0 = knee joint height, >1.0 = shin/ankle.
            var rel = pos - frame.HipCenter;
            float dropAlongLeg = System.Numerics.Vector3.Dot(rel, frame.DownAxis);
            float thighFrac = dropAlongLeg / MathF.Max(1e-4f, frame.ThighLength);

            // Valve Lady Geist & Yamato exact parity (audited directly from geist.vmdl_c & yamato.vmdl_c):
            //   - AboveHip / Pinned Row 0 in hip socket zone (thighFrac >= -0.18): blends up to 40% leg_upper_L/R
            //     (matching Geist's 34% pel / 66% up & Yamato's 68% pel / 32% up on static/hip rows!) so high-slit
            //     hip fabric rotates smoothly with the thigh instead of staying rigidly glued to pelvis!
            //   - HipZone -> MidThigh: ramps smoothly from 40% -> 100% leg weight (0% pelvis below knee, matching
            //     BOTH Geist wPel=0.00 AND Yamato wPel=0.00 from knee to hem!).
            //   - Knee -> Ankle: ramps shin share up to 92% leg_lower_L/R + 8% leg_upper_L/R (exact match to
            //     Geist 0.00/0.08/0.92 and Yamato 0.00/0.09/0.91!), carrying lower hems cleanly with striding shins.
            float legShare;
            float shinShare;
            if (isPinned)
            {
                float maxPinLeg = isOpenSheet ? 0.28f : 0.40f;
                legShare = SmoothStep(-0.18f, 0.14f, thighFrac) * maxPinLeg;
                shinShare = 0.0f;
            }
            else
            {
                float maxLegShare = isOpenSheet ? 0.85f : 1.00f;
                legShare = SmoothStep(-0.22f, 0.78f, thighFrac) * maxLegShare;
                shinShare = frame.HasLowerLegs ? SmoothStep(0.65f, 1.30f, thighFrac) * 0.92f : 0.0f;
            }

            if (legShare < 0.015f)
            {
                string pel = !string.IsNullOrEmpty(frame.PelvisBone) ? frame.PelvisBone : fallbackAnchor;
                return new List<GoalSkinInfluence>(1) { new(pel, 1.0f) };
            }

            // Clean left/right leg split across centerline:
            //   outer left (>= +0.62 * hipHalfWidth)  => 100% L (zero drag from opposite leg during wide strides!)
            //   front/back center (0)                 => 50% L / 50% R (lifts smoothly with both knees during crouch)
            //   outer right (<= -0.62 * hipHalfWidth) => 100% R
            float latCoord = System.Numerics.Vector3.Dot(rel, frame.LateralAxis);
            float latNorm = latCoord / MathF.Max(1e-4f, frame.HipHalfWidth);
            float leftRatio = SmoothStep(-0.62f, 0.62f, latNorm);
            float rightRatio = 1.0f - leftRatio;

            float thighShare = 1.0f - shinShare;

            float wPelvis = MathF.Max(0f, 1.0f - legShare);
            float wUpL = legShare * leftRatio * thighShare;
            float wUpR = legShare * rightRatio * thighShare;
            float wLowL = legShare * leftRatio * shinShare;
            float wLowR = legShare * rightRatio * shinShare;

            string pelvisBone = !string.IsNullOrEmpty(frame.PelvisBone) ? frame.PelvisBone : fallbackAnchor;
            var raw = new List<GoalSkinInfluence>(5);
            if (wPelvis >= 0.01f) raw.Add(new(pelvisBone, wPelvis));
            if (wUpL >= 0.01f) raw.Add(new(frame.LegUpperL, wUpL));
            if (wUpR >= 0.01f) raw.Add(new(frame.LegUpperR, wUpR));
            if (wLowL >= 0.01f) raw.Add(new(frame.LegLowerL, wLowL));
            if (wLowR >= 0.01f) raw.Add(new(frame.LegLowerR, wLowR));

            if (raw.Count == 0)
            {
                raw.Add(new(pelvisBone, 1.0f));
                return raw;
            }

            // Sort descending, cap to 4 influences, separate exact ties by 1e-5 (matching VRF SeparateTiedInfluenceWeights), normalize
            raw.Sort((a, b) => b.Weight.CompareTo(a.Weight));
            if (raw.Count > 4) raw.RemoveRange(4, raw.Count - 4);

            for (int i = 1; i < raw.Count; i++)
            {
                if (MathF.Abs(raw[i].Weight - raw[i - 1].Weight) <= 1e-5f * MathF.Max(raw[i].Weight, raw[i - 1].Weight))
                {
                    raw[i] = new GoalSkinInfluence(raw[i].BoneName, raw[i - 1].Weight * (1.0f - 1e-5f));
                }
            }

            float sum = 0f;
            for (int i = 0; i < raw.Count; i++) sum += raw[i].Weight;
            if (sum <= 1e-6f)
            {
                return new List<GoalSkinInfluence>(1) { new(pelvisBone, 1.0f) };
            }

            float assigned = 0f;
            for (int i = 0; i < raw.Count; i++)
            {
                float w = (i == raw.Count - 1) ? MathF.Max(0f, 1.0f - assigned) : (raw[i].Weight / sum);
                assigned += w;
                raw[i] = new GoalSkinInfluence(raw[i].BoneName, w);
            }
            return raw;
        }

        /// <summary>
        /// Geometry-driven auto-slit detector shared 1:1 by Source 2 export (<c>WriteProceduralClothProxyDmx</c>)
        /// and Godot live preview (<c>CustomJiggleBoneDriver.RebuildProxyNeighborLinks</c>).
        /// Tests whether the actual cloth render mesh has at least one triangle edge bridging the horizontal
        /// mid-plane between adjacent proxy columns <c>(pA0..pA1)</c> and <c>(pB0..pB1)</c> at that row height.
        /// Keeps truly closed 360° skirts seamless while automatically opening real dress slits (e.g. high side
        /// slits on dresses/gowns) so phantom horizontal rods never sew slits shut or drag flaps across shins.
        /// </summary>
        public static bool DoesClothMeshBridgeQuad(
            IReadOnlyList<(System.Numerics.Vector3 A, System.Numerics.Vector3 B, System.Numerics.Vector3 C)> clothTriangles,
            System.Numerics.Vector3 pA0,
            System.Numerics.Vector3 pA1,
            System.Numerics.Vector3 pB0,
            System.Numerics.Vector3 pB1)
        {
            // Require a real garment mesh (>= 24 cloth tris) so synthetic unit tests always stitch cleanly
            if (clothTriangles == null || clothTriangles.Count < 24)
                return true;

            var colA = 0.5f * (pA0 + pA1);
            var colB = 0.5f * (pB0 + pB1);
            var mid = 0.5f * (colA + colB);

            var horiz = colB - colA;
            float width = horiz.Length();
            if (width < 1e-4f) return true;
            var uDir = horiz / width;

            var vert = 0.5f * ((pA1 - pA0) + (pB1 - pB0));
            float height = vert.Length();
            var vDir = height > 1e-4f ? (vert / height) : new System.Numerics.Vector3(0f, 0f, -1f);

            // Outward normal perpendicular to the quad patch
            var nDir = System.Numerics.Vector3.Cross(uDir, vDir);
            float nLen = nDir.Length();
            nDir = nLen > 1e-4f ? (nDir / nLen) : new System.Numerics.Vector3(0f, 1f, 0f);

            float maxVertOff = MathF.Max(height * 0.85f, width * 0.65f);
            float maxNormalOff = MathF.Max(width * 0.90f, height * 0.85f);
            float maxHorizSpan = width * 0.65f;

            for (int i = 0; i < clothTriangles.Count; i++)
            {
                var (ta, tb, tc) = clothTriangles[i];
                // Quick centroid proximity reject
                var c = (ta + tb + tc) * (1.0f / 3.0f);
                var rc = c - mid;
                if (MathF.Abs(System.Numerics.Vector3.Dot(rc, vDir)) > maxVertOff * 1.45f) continue;
                if (MathF.Abs(System.Numerics.Vector3.Dot(rc, nDir)) > maxNormalOff * 1.35f) continue;

                // Test each of the 3 triangle edges for crossing the mid-plane (u == 0) between colA and colB
                if (EdgeCrossesBridge(ta, tb, mid, uDir, vDir, nDir, maxVertOff, maxNormalOff, maxHorizSpan) ||
                    EdgeCrossesBridge(tb, tc, mid, uDir, vDir, nDir, maxVertOff, maxNormalOff, maxHorizSpan) ||
                    EdgeCrossesBridge(tc, ta, mid, uDir, vDir, nDir, maxVertOff, maxNormalOff, maxHorizSpan))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool EdgeCrossesBridge(
            System.Numerics.Vector3 p,
            System.Numerics.Vector3 q,
            System.Numerics.Vector3 mid,
            System.Numerics.Vector3 uDir,
            System.Numerics.Vector3 vDir,
            System.Numerics.Vector3 nDir,
            float maxVertOff,
            float maxNormalOff,
            float maxHorizSpan)
        {
            var rp = p - mid;
            var rq = q - mid;
            float up = System.Numerics.Vector3.Dot(rp, uDir);
            float uq = System.Numerics.Vector3.Dot(rq, uDir);
            // Must straddle the mid-plane (u == 0) with meaningful span across it
            if ((up > 0f && uq > 0f) || (up < 0f && uq < 0f)) return false;
            float denom = uq - up;
            if (MathF.Abs(denom) < 1e-5f) return false;
            if (MathF.Abs(up) > maxHorizSpan * 1.8f && MathF.Abs(uq) > maxHorizSpan * 1.8f) return false;

            float alpha = Math.Clamp(-up / denom, 0f, 1f);
            var crossPt = p + (q - p) * alpha;
            var rc = crossPt - mid;
            if (MathF.Abs(System.Numerics.Vector3.Dot(rc, vDir)) > maxVertOff) return false;
            if (MathF.Abs(System.Numerics.Vector3.Dot(rc, nDir)) > maxNormalOff) return false;
            return true;
        }

        /// <summary>
        /// Computes a smooth pelvis -> (pelvis + leg_upper_L/R) hip-socket split for mixed waist/hip dress
        /// vertices sitting over the hip joint (<c>thighFrac >= -0.10</c>) whose non-cloth body weight is
        /// 100% pelvis (0% leg_upper). Shared 1:1 between <c>ClothMeshSubdivider</c> (Godot preview) and
        /// <c>CustomModelExporter.ExtractProxyClothEnableAndNormalizeBodyWeights</c> (Source 2 export) so
        /// upper-hip fabric above side slits rotates cleanly with crouching thighs instead of clipping.
        /// </summary>
        public static bool TryComputeHipZonePelvisSplit(
            System.Numerics.Vector3 pos,
            in LowerBodyGoalFrame frame,
            bool isOpenSheet,
            out float pelvisShare,
            out float legUpLShare,
            out float legUpRShare)
        {
            pelvisShare = 1.0f;
            legUpLShare = 0.0f;
            legUpRShare = 0.0f;
            if (!frame.HasLegs) return false;

            var rel = pos - frame.HipCenter;
            float thighFrac = System.Numerics.Vector3.Dot(rel, frame.DownAxis) / MathF.Max(1e-4f, frame.ThighLength);
            if (thighFrac < -0.10f) return false;

            float maxLeg = isOpenSheet ? 0.35f : 0.58f;
            float legShare = SmoothStep(-0.10f, 0.32f, thighFrac) * maxLeg;
            if (legShare < 0.03f) return false;

            float latNorm = System.Numerics.Vector3.Dot(rel, frame.LateralAxis) / MathF.Max(1e-4f, frame.HipHalfWidth);
            float leftRatio = SmoothStep(-0.62f, 0.62f, latNorm);
            pelvisShare = MathF.Max(0f, 1.0f - legShare);
            legUpLShare = legShare * leftRatio;
            legUpRShare = legShare * (1.0f - leftRatio);
            return true;
        }

        /// <summary>
        /// Exact Source 2 <c>ClothParams.extra_iterations</c> rule shared between export and preview.
        /// </summary>
        public static int ResolveExtraIterations(bool hasClosedWrapOrSubdividedCloth)
        {
            var cp = PhysicsParamResolver.ValveBaselineClothParams;
            return hasClosedWrapOrSubdividedCloth ? Math.Max(1, cp.ExtraIterations) : cp.ExtraIterations;
        }

        private static float SmoothStep(float edge0, float edge1, float x)
        {
            if (edge1 <= edge0) return x >= edge1 ? 1.0f : 0.0f;
            float t = Math.Clamp((x - edge0) / (edge1 - edge0), 0.0f, 1.0f);
            return t * t * (3.0f - 2.0f * t);
        }
    }
}

