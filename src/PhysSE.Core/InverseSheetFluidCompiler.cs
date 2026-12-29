using System;
namespace PhysSE.Core
{
    internal static class InverseSheetFluidCompiler
    {
        internal static void CompileSheetDeformations(InverseSceneSpec spec, CompiledInversePlan plan, InverseEventSeedTracker seedTracker)
        {
            foreach (var s in spec.SheetDeformations)
            {
                if (s.BendAngleRad <= 1e-4f && s.BendingAngularSpeedRadSec <= 1e-4f
                    && s.CurvatureChangePerM <= 1e-4f && s.BucklingSnapCount <= 0 && s.SlidingSpeedMs <= 1e-4f
                    && s.TearingSpeedMs <= 1e-4f) continue;
                var sheet = plan.PartsById[s.SheetPartId];
                var contact = !string.IsNullOrEmpty(s.ContactPartId) ? plan.PartsById[s.ContactPartId] : null;
                float[] dimensions = { sheet.Spec.DimensionsM.X, sheet.Spec.DimensionsM.Y, sheet.Spec.DimensionsM.Z };
                Array.Sort(dimensions);
                float thickM = s.ThicknessM > 0f ? s.ThicknessM
                    : (sheet.EffectiveWallM > 0f ? sheet.EffectiveWallM : dimensions[0]);
                float lenM = Math.Max(0.01f, dimensions[2]), widthM = Math.Max(0.005f, dimensions[1]);
                float areaM2 = lenM * widthM;
                float eGpa = s.BendingModulusGpa > 0f ? s.BendingModulusGpa : sheet.MaterialDef.YoungsModulusGpa;
                float ePa = eGpa * 1e9f, rho = sheet.MaterialDef.DensityKgM3;
                float arealMass = rho * thickM;
                float sheetRealMassKg = arealMass * areaM2;
                float stiff01 = MathEx.Clamp01(((float)Math.Log10(Math.Max(0.005, eGpa)) + 2.2f) / 3.8f);
                float flexHz = WarpDistilledPhysics.ComputeSheetFlexuralFreqHz(lenM, thickM, ePa, rho, s.InPlaneTensionNPerM);
                float omegaEff = Math.Max(0.5f, s.BendingAngularSpeedRadSec > 1e-4f
                    ? s.BendingAngularSpeedRadSec : s.BendAngleRad / Math.Max(0.05f, s.DurationSec));
                float snapTau = WarpDistilledPhysics.ComputeSheetSnapPulseWidthSec(lenM, thickM, ePa, rho, omegaEff);
                float bendDrive = MathEx.Clamp01(s.BendAngleRad / 2.2f + s.BendingAngularSpeedRadSec / 8.0f);
                float porosity = sheet.MaterialDef.Porosity, visco = sheet.MaterialDef.ViscoelasticLoss;
                float rough = sheet.EquivalentBody.Roughness;
                var paperParams = new PaperSheetParams
                {
                    ThicknessMm = MathEx.Clamp(thickM * 1000f, 0.03f, 2.0f), Stiffness = stiff01,
                    EventCount = MathEx.Clamp(s.CycleCount, 1, 16),
                    GestureSpeed = MathEx.Clamp(0.68f / Math.Max(0.12f, s.DurationSec / Math.Max(1, s.CycleCount)), 0.2f, 3.0f),
                    FrictionMix = bendDrive > 0.01f ? MathEx.Clamp01((0.45f + 0.55f * rough)
                        * (1f - 0.30f * visco) * (0.45f + 0.55f * bendDrive)) : 0f,
                    SnapMix = bendDrive > 0.01f ? MathEx.Clamp01((0.15f + 0.85f * stiff01)
                        * (1f - 0.78f * porosity) * (0.35f + 0.65f * bendDrive)) : 0f,
                    FlutterMix = bendDrive > 0.01f ? MathEx.Clamp01((0.35f + 0.65f * MathEx.Clamp01(areaM2 / 0.045f))
                        * (0.45f + 0.55f * bendDrive)) : 0f
                };
                Vec3 dir = s.TravelDirection.Length > 1e-4f ? s.TravelDirection.Normalized : new Vec3(1f, 0f, 0f);
                var ev = new InverseSheetDeformationEvent
                {
                    StartTimeSec = s.StartTimeSec, DurationSec = s.DurationSec, SheetPart = sheet, ContactPart = contact,
                    StartPositionM = sheet.Spec.PositionM,
                    EndPositionM = sheet.Spec.PositionM + dir * MathEx.Clamp(s.SlidingSpeedMs * s.DurationSec
                        + s.TearingSpeedMs * s.DurationSec * 0.5f, 0f, 0.8f),
                    ThicknessM = thickM, BendingModulusGpa = eGpa, InPlaneTensionNPerM = s.InPlaneTensionNPerM,
                    AreaM2 = areaM2, LengthM = lenM, FlexFreqHz = flexHz, SnapPulseWidthSec = snapTau,
                    Porosity = porosity, ViscoelasticLoss = visco, Stiffness01 = stiff01, Roughness = rough,
                    BendAngleRad = s.BendAngleRad, BendingAngularSpeedRadSec = s.BendingAngularSpeedRadSec,
                    CurvatureChangePerM = s.CurvatureChangePerM, SlidingSpeedMs = s.SlidingSpeedMs,
                    NormalContactForceN = s.NormalContactForceN, TearingSpeedMs = s.TearingSpeedMs,
                    CycleCount = s.CycleCount, DerivedPaperParams = paperParams
                };
                var rng = new DeterministicRng(seedTracker.NextSeed(InverseEventSeed.ForSheetDeformationSpec(spec.Seed, s)));
                float kappaCrit = 2.5f / Math.Max(0.04f, lenM);
                int snaps = s.BucklingSnapCount > 0 ? MathEx.Clamp(s.BucklingSnapCount, 1, 32)
                    : (s.CurvatureChangePerM > kappaCrit
                        ? MathEx.Clamp((int)Math.Round(s.CurvatureChangePerM / kappaCrit * 1.4f), 2, 24) : 0);
                float rigidity = ePa * thickM * thickM * thickM / (12f * 0.91f);
                // Buckling releases bending energy in a local patch, with curvature set by its radius.
                float bucklingRadiusM = (float)Math.Sqrt(Math.Max(1e-6f, thickM * lenM));
                float kappa = Math.Max(1f / bucklingRadiusM, Math.Max(kappaCrit, s.CurvatureChangePerM));
                float patchAreaM2 = Math.Min(areaM2, (float)Math.PI * bucklingRadiusM * bucklingRadiusM);
                float baseE = 0.5f * rigidity * kappa * kappa * patchAreaM2 * (1f - 0.85f * porosity);
                if (s.BucklingSnapCount > 0) baseE = Math.Max(baseE, 2e-8f);
                if (snaps > 0 && baseE > 1e-8f)
                {
                    // Disjoint time strata keep the irregular pulses ordered and their energies paired.
                    for (int i = 0; i < snaps; i++)
                    {
                        ev.BucklingSnapTimesSec.Add(s.StartTimeSec + s.DurationSec * (i + rng.Range(0.15f, 0.85f)) / snaps);
                        ev.BucklingSnapEnergiesJ.Add(baseE * rng.Range(0.65f, 1.35f));
                    }
                }
                if (s.TearingSpeedMs > 1e-4f)
                {
                    float tearStrength = s.TearStrengthMpa > 0f ? s.TearStrengthMpa
                        : Math.Max(0.5f, eGpa * 12f * (1f - 0.45f * porosity));
                    float stress = s.TensileStressMpa > 0f ? s.TensileStressMpa
                        : tearStrength * (1.18f + 0.42f * s.TearingSpeedMs);
                    if (stress >= tearStrength)
                        ev.TearSeverity = MathEx.Clamp01(0.45f + 0.55f * (stress / tearStrength - 1f));
                }
                plan.SheetDeformations.Add(ev);
                if (contact != null && arealMass > 0.35f && bendDrive > 0.20f
                    && s.SlidingSpeedMs <= 1e-4f && s.TearingSpeedMs <= 1e-4f)
                {
                    float cycleDur = s.DurationSec / paperParams.EventCount;
                    for (int i = 0; i < paperParams.EventCount; i++)
                        InverseImpactCompiler.AddImpact(plan, s.StartTimeSec + i * cycleDur + cycleDur * 0.81f, sheet, contact,
                            Math.Min(0.015f, 0.25f * sheetRealMassKg),
                            MathEx.Clamp(omegaEff * lenM * 0.14f, 0.06f, 0.32f), support: 0.08f);
                }
            }
        }
        internal static void CompileFluidInteractions(InverseSceneSpec spec, CompiledInversePlan plan)
        {
            foreach (var s in spec.FluidInteractions)
            {
                if (s.VolumeFlowRateM3PerSec <= 1e-8f && s.DropHeightM <= 1e-5f && s.ImpactSpeedMs <= 1e-4f) continue;
                var fluid = !string.IsNullOrEmpty(s.FluidPartId) ? plan.PartsById[s.FluidPartId] : null;
                if (fluid != null && fluid.Spec.Material != MaterialId.Water)
                    InverseImpactCompiler.AddDiagnosticOnce(plan, $"Fluid material {fluid.Spec.Material} approximated with hydrodynamic water solver.");
                var container = !string.IsNullOrEmpty(s.ContainerPartId) ? plan.PartsById[s.ContainerPartId] : null;
                var impactor = !string.IsNullOrEmpty(s.ImpactorPartId) ? plan.PartsById[s.ImpactorPartId] : null;
                Vec3 entryPos = s.EntryPositionM.HasValue ? s.EntryPositionM.Value
                    : (container != null ? container.Spec.PositionM : (fluid != null ? fluid.Spec.PositionM
                        : (impactor != null ? impactor.Spec.PositionM : spec.Parts[0].PositionM)));
                float wallM = 0f, inR = 0f, inH = 0f, openR = 0f;
                if (container != null)
                {
                    wallM = container.IsHollow ? container.EffectiveWallM : Math.Max(0.002f, InverseImpactCompiler.MinDimension(container) * 0.06f);
                    float inX = Math.Max(0.015f, container.Spec.DimensionsM.X - 2f * wallM);
                    float inZ = Math.Max(0.015f, container.Spec.DimensionsM.Z - 2f * wallM);
                    inR = 0.5f * (float)Math.Sqrt(inX * inZ);
                    inH = Math.Max(0.025f, container.Spec.DimensionsM.Y - container.EffectiveBottomWallM);
                    openR = container.OpenApertureAreaM2 > 1e-6f
                        ? Math.Min(inR, (float)Math.Sqrt(container.OpenApertureAreaM2 / Math.PI)) : inR * 0.88f;
                }
                float wallCoupling = container == null ? 0f : (container.IsHollow
                    ? MathEx.Clamp(0.18f + 0.35f * (1f - MathEx.Clamp01(container.MaterialDef.BaseDamping / 50f)), 0.08f, 0.50f) : 0.06f);
                if (s.VolumeFlowRateM3PerSec > 1e-8f)
                {
                    float dur = s.DurationSec > 0f ? s.DurationSec : 2.6f;
                    float jetArea = (float)Math.PI * s.JetDiameterM * s.JetDiameterM * 0.25f;
                    float v0 = s.VolumeFlowRateM3PerSec / Math.Max(1e-7f, jetArea);
                    float vJet = Math.Min(45f, (float)Math.Sqrt(v0 * v0 + 2f * s.GravityMps2 * s.JetDropHeightM));
                    float initFill = MathEx.Clamp(s.InitialFillRatio, 0.01f, 0.92f), finalFill = initFill;
                    float fillEndTime = dur, overflowVol = 0f;
                    float startCavHz = 0f, endCavHz = 0f, wallStart = 1f, wallEnd = 1f;
                    if (container != null)
                    {
                        float volume = (float)Math.PI * inR * inR * inH;
                        float remainVol = Math.Max(0f, (0.94f - initFill) * volume);
                        fillEndTime = s.VolumeFlowRateM3PerSec > 1e-9f ? Math.Min(dur, remainVol / s.VolumeFlowRateM3PerSec) : dur;
                        overflowVol = Math.Max(0f, s.VolumeFlowRateM3PerSec * dur - remainVol);
                        if (overflowVol > 1e-7f)
                            InverseImpactCompiler.AddDiagnosticOnce(plan, "Fluid pour volume exceeded container fill capacity.");
                        finalFill = MathEx.Clamp(initFill + s.VolumeFlowRateM3PerSec * dur / Math.Max(1e-5f, volume), initFill, 0.94f);
                        startCavHz = WarpDistilledPhysics.ComputeVariableCavityFreqHz(inH * (1f - initFill), inR, openR, wallM);
                        endCavHz = WarpDistilledPhysics.ComputeVariableCavityFreqHz(inH * (1f - finalFill), inR, openR, wallM);
                        wallStart = WarpDistilledPhysics.ComputeFluidLoadedWallFreqRatio(initFill, inR, wallM, container.MaterialDef.DensityKgM3);
                        wallEnd = WarpDistilledPhysics.ComputeFluidLoadedWallFreqRatio(finalFill, inR, wallM, container.MaterialDef.DensityKgM3);
                    }
                    float meanDepth = s.FluidDepthM > 0f ? s.FluidDepthM : (container != null
                        ? MathEx.Clamp(inH * 0.5f * (initFill + finalFill), 0.008f, 1.5f)
                        : (fluid != null ? MathEx.Clamp(fluid.Spec.DimensionsM.Y, 0.008f, 3.0f) : 0.08f));
                    float flowSpeed = container != null ? MathEx.Clamp(0.32f + 0.32f * vJet, 0.25f, 2.2f)
                        : MathEx.Clamp(Math.Max(vJet * 0.65f, s.VolumeFlowRateM3PerSec
                            / Math.Max(0.002f, meanDepth * (fluid != null ? fluid.Spec.DimensionsM.X : 0.35f))), 0.12f, 7.5f);
                    float aeration = s.AerationRatio >= 0f ? s.AerationRatio
                        : (container != null ? MathEx.Clamp01(0.45f + 0.35f * MathEx.Clamp01(vJet / 4.0f))
                            : MathEx.Clamp01(0.24f + 0.48f * MathEx.Clamp01((vJet - 0.5f) / 3.5f)));
                    plan.FluidPours.Add(new InverseFluidPourEvent
                    {
                        StartTimeSec = s.StartTimeSec, DurationSec = dur, FluidPart = fluid, ContainerPart = container,
                        FillEndTimeSec = fillEndTime, OverflowVolumeM3 = overflowVol,
                        EntryPositionM = entryPos, VolumeFlowRateM3PerSec = s.VolumeFlowRateM3PerSec,
                        JetSpeedMs = vJet, JetDiameterM = s.JetDiameterM, JetDropHeightM = s.JetDropHeightM,
                        InitialFillRatio = initFill, FinalFillRatio = finalFill, ContainerInnerRadiusM = inR,
                        ContainerInnerHeightM = inH, ContainerOpenRadiusM = openR, ContainerWallThicknessM = wallM,
                        StartCavityFreqHz = startCavHz, EndCavityFreqHz = endCavHz,
                        WallFreqRatioStart = wallStart, WallFreqRatioEnd = wallEnd, WallCouplingGain = wallCoupling,
                        DerivedFlowParams = new FlowingWaterParams
                        {
                            FlowSpeedMs = flowSpeed, WaterDepthM = meanDepth,
                            SlopeDeg = container != null ? MathEx.Clamp(3f + s.JetDropHeightM * 14f, 3f, 16f)
                                : MathEx.Clamp(s.ChannelSlopeDeg, 0f, 45f),
                            BedRoughnessM = s.BedRoughnessM, Aeration = aeration
                        }
                    });
                }
                if (impactor != null && (s.DropHeightM > 1e-5f || s.ImpactSpeedMs > 1e-4f))
                {
                    bool falling = s.DropHeightM > 1e-5f && s.GravityMps2 > 0.01f;
                    float vImp = falling ? (float)Math.Sqrt(s.ImpactSpeedMs * s.ImpactSpeedMs
                        + 2f * s.GravityMps2 * s.DropHeightM) : s.ImpactSpeedMs;
                    float tFall = falling ? Math.Max(0f, (vImp - s.ImpactSpeedMs) / s.GravityMps2) : 0f;
                    // A height alone cannot produce an impact in zero gravity.
                    if (vImp <= 1e-4f) continue;
                    float depthM = s.FluidDepthM > 0f ? s.FluidDepthM : (container != null
                        ? MathEx.Clamp(inH * Math.Max(0.08f, s.InitialFillRatio), 0.015f, 2.5f)
                        : (fluid != null ? MathEx.Clamp(fluid.Spec.DimensionsM.Y, 0.005f, 3.0f) : 0.28f));
                    float splash = s.SurfaceBreakupRatio >= 0f ? s.SurfaceBreakupRatio : MathEx.Clamp01(0.28f
                        + 0.55f * MathEx.Clamp01(vImp / 5.5f) * MathEx.Clamp01(impactor.EquivalentBody.Size / 0.06f));
                    var waterBody = new BodyParams
                    {
                        Material = MaterialId.Water, Shape = ShapeKind.WaterPool, IsStatic = true,
                        Position = entryPos, WaterDepth = depthM,
                        Size = container != null ? 2f * inR : (fluid != null ? fluid.EquivalentBody.Size : 1f),
                        SizeX = container != null ? 2f * inR : (fluid != null ? fluid.Spec.DimensionsM.X : 1f),
                        SizeY = depthM,
                        SizeZ = container != null ? 2f * inR : (fluid != null ? fluid.Spec.DimensionsM.Z : 1f),
                        Resonance = fluid != null ? fluid.EquivalentBody.Resonance : MaterialLibrary.Get(MaterialId.Water).DefaultResonance
                    };
                    float tailSec = FluidAcousticsSimulator.EstimateUnifiedSloshTailSec(impactor.EquivalentBody, waterBody, vImp, splash, depthM);
                    float fill = MathEx.Clamp(s.InitialFillRatio, 0.01f, 0.92f);
                    float cavHz = 0f, cavLen = 0f, wallRatio = 1f;
                    if (container != null)
                    {
                        cavHz = WarpDistilledPhysics.ComputeVariableCavityFreqHz(inH * (1f - fill), inR, openR, wallM);
                        cavLen = 343f / (4f * cavHz);
                        wallRatio = WarpDistilledPhysics.ComputeFluidLoadedWallFreqRatio(fill, inR, wallM, container.MaterialDef.DensityKgM3);
                    }
                    plan.FluidImpacts.Add(new InverseFluidImpactEvent
                    {
                        TimeSec = s.StartTimeSec + tFall, ImpactorPart = impactor, FluidPart = fluid, ContainerPart = container,
                        EntryPositionM = entryPos, ImpactSpeedMs = vImp, WaterDepthM = depthM, SplashAmount = splash,
                        EstimatedTailSec = tailSec, FillRatio = fill, CavityFreqHz = cavHz, CavityLengthM = cavLen,
                        WallFreqRatio = wallRatio,
                        WallCouplingGain = container == null ? 0f : (container.IsHollow
                            ? MathEx.Clamp(0.28f + 0.45f * (1f - MathEx.Clamp01(container.MaterialDef.BaseDamping / 50f)), 0.14f, 0.68f) : 0.08f)
                    });
                }
            }
        }
    }
}
