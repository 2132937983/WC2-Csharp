namespace WC2.AI;

public sealed partial record AiPolicy
{
    // Work limits/geographic granularity are separate from commander choices.
    public int OperationalFrontWidth { get; init; } = 5;
    public int OperationalRadius { get; init; } = 3;
    public int OperationalPlanningNodes { get; init; } = 16384;
    public int ResponsePlanningNodes { get; init; } = 4096;
    public int ResponseCandidates { get; init; } = 6;
    public int ResponseActions { get; init; } = 24;
    public int LandingIslandSpan { get; init; } = 3;
    public double DefenceEnterRisk { get; init; } = .2;
    public double DefenceExitRisk { get; init; } = .08;
    public double DefenceStrengthRatio { get; init; } = 1.1;
    public double BudgetPressureWeight { get; init; } = 1;
    public double BudgetProgressWeight { get; init; } = .25;
    public double BudgetStallWeight { get; init; } = .5;
    public double BudgetDifficultyWeight { get; init; } = .5;
    public double BudgetSaveDelayPenalty { get; init; } = .2;
    public double ReinforceResistanceRatio { get; init; } = 1.5;
    public double PlanSwitchMargin { get; init; } = .2;
    public double PlanReinforcementShare { get; init; } = .25;
    public double OffensivePreference { get; init; } = 1;
    public double DefensivePreference { get; init; } = 1;
    public double HoldGroundPreference { get; init; } = 1;
    public double ConcentrationPreference { get; init; } = 1;
    public double RetreatPreference { get; init; } = 0;
    public double FutureRiskWeight { get; init; } = .8;
    public double AttackOpportunityWeight { get; init; } = 1;
    public int EliminationRadius { get; init; } = 2;
    public int EliminationMaxPlans { get; init; } = 2;
    public int EliminationPlanningNodes { get; init; } = 8192;
    public double EliminationPreference { get; init; } = 60;
    public int EliminationStallTurns { get; init; } = 6;
    public double AttackRiskAcceptanceRatio { get; init; } = 1.4;
    public int AttackOpportunityNodes { get; init; } = 2048;
    public int CombatStrikeCandidates { get; init; } = 4;
    public int CombatStrikePlanningNodes { get; init; } = 8192;
    public double CombatRecruitPreference { get; init; } = 1;
    public double CombatEquivalentOutputRatio { get; init; } = .9;
    public double CombatRecruitLossTolerance { get; init; } = .25;
    public double ContinuationWeight { get; init; } = .35;
    public double RetreatProductionRiskWeight { get; init; } = 1;
    public double OperationalLossTolerance { get; init; } = .6;
    public int OperationalMinimumGuard { get; init; } = 1;
    public int ProtectedIncomeTurns { get; init; } = 3;
    public double OperationalDemandBase { get; init; } = 35;
    public double OperationalDemandCap { get; init; } = 100;
    public double OperationalAttackBonus { get; init; } = 45;
    public double OperationalInfluenceShare { get; init; } = .2;
    public double OperationalApproachBonus { get; init; } = 25;
    public double OperationalRecruitCap { get; init; } = 120;
    public double OperationalDurabilityWeight { get; init; } = .15;
    public double OperationalHarvestMultiplier { get; init; } = 1.5;
    public double ProtectedProductionWeight { get; init; } = 10;
    public double ResponsePowerWeight { get; init; } = .25;
    public int CombatRecruitBatch { get; init; } = 4;
    public int ProductionPlanningNodes { get; init; } = 8192;
    public int ProductionStep { get; init; } = 2;
    public int DeterministicBatchSize { get; init; } = 16;
    public int ExpansionRelayDepth { get; init; } = 3;
    public int ExpansionRelayRadius { get; init; } = 12;
    public int ExpansionRelayNodes { get; init; } = 4096;
    public int FortificationPlanningNodes { get; init; } = 2048;
    public double FortificationProtectionWeight { get; init; } = 1;
    public double FortificationCounterWeight { get; init; } = .5;
    public double RecruitAttackContinuityWeight { get; init; } = .5;
    public int ProtectionPlanningNodes { get; init; } = 2048;
    public double ProtectionCoverRatio { get; init; } = 1.25;
    public double ProtectionValueWeight { get; init; } = 1;
    public double ProtectionExposureTolerance { get; init; } = .65;
    public double ProtectionOpportunityWeight { get; init; } = .35;
    public double RecruitHarvestStrengthReference { get; init; } = 80;
    public double RecruitHarvestOutputWeight { get; init; } = .6;
    public double RecruitHarvestDurabilityWeight { get; init; } = .35;
    public int AdvantagePlanningNodes { get; init; } = 4096;
    public int AdvantageDensityRadius { get; init; } = 2;
    public double AdvantageEnemyUnitDensity { get; init; } = .5;
    public double AdvantageEnemyPowerDensity { get; init; } = 20;
    public double AdvantageExpansionPreference { get; init; } = 1;
    public double AdvantageTravelCost { get; init; } = 4;
    // Expansion is opportunistic. Each turn it waits behind a viable frontal
    // push reduces its planning and budget priority.
    public double AdvantageDelayPenalty { get; init; } = .2;
    public int SiegeReinforceStallTurns { get; init; } = 2;
    public double SiegeProgressFraction { get; init; } = .01;
    public int SiegeRecruitPlanningNodes { get; init; } = 2048;
    public double SiegeRecruitOutputWeight { get; init; } = .8;
    public double SiegeRecruitDurabilityWeight { get; init; } = .2;
    public double SiegeRecruitCounterWeight { get; init; } = .6;
    public double SiegeRecruitSafeFireWeight { get; init; } = .4;
    public int CoastalDefenseRadius { get; init; } = 4;
    public int CoastalDefenseMaxPlans { get; init; } = 2;
    public int CoastalDefensePlanningNodes { get; init; } = 2048;
    public double CoastalDefenseStrengthRatio { get; init; } = 1.2;
    public double CoastalDefensePreference { get; init; } = 1;
    public int BridgeheadHoldTurns { get; init; } = 1;
    public int BridgeheadPlanningNodes { get; init; } = 4096;
    public double BridgeheadExpansionPreference { get; init; } = 1;
    public int LandingRouteToleranceTurns { get; init; } = 2;
    public int LandingRoutePlanningNodes { get; init; } = 4096;
    // 0: full tactical, 1: legacy unit-only rear control, 2: deeper rear holds.
    public int RearCommandMode { get; init; } = 1;
    public double RearDominanceRatio { get; init; } = 2.2;
    public double RearNationalUnitShare { get; init; } = .4;
    public double RearIndustryWeight { get; init; } = 2;
    public int RearLegacyDepth { get; init; } = 6;
    public int RearHoldDepth { get; init; } = 10;
    public int ProtectionLowHp { get; init; } = 80;
    public int ProtectionAbsoluteCoverHp { get; init; } = 120;
    public double CombatMaxHpTargetWeight { get; init; } = .15;
    public int BreakoutPlanningNodes { get; init; } = 8192;
    public double BreakoutWeaknessRatio { get; init; } = 1.5;
    public double BreakoutThreatReduction { get; init; } = .85;
    public int LocalCounterPlanningNodes { get; init; } = 8192;
    public int SiegeAssaultStallTurns { get; init; } = 5;
    public int LandBypassStallTurns { get; init; } = 4;
    public int LandAttackReplanStallTurns { get; init; } = 8;
    public int LandingDepartureEnemyDistance { get; init; } = 5;
    public int ForceCommitmentTurns { get; init; } = 2;
    // A command this large is periodically re-formed from colocated armies so
    // separate fronts do not remain under one stale task owner.
    public int ForceLargeClusterUnitThreshold { get; init; } = 25;
    public int ForceReinforcementRadius { get; init; } = 6;
    public int ForceGuardSeedSpacing { get; init; } = 2;
    public int ForceAssemblyRadius { get; init; } = 2;
    public int ForceMutualSupportTurns { get; init; } = 2;
    public double ForceLandingTravelRatio { get; init; } = 1.5;
    public int ForceManeuverSlack { get; init; } = 1;
    public double ForceTaskPowerRatio { get; init; } = 1.2;
    public double ForceSplitCohesionWeight { get; init; } = .25;
    public double ForceGarrisonPowerFraction { get; init; } = .15;
    public double ForceProgressWeight { get; init; } = .1;
    public double ForceRecruitDeficitWeight { get; init; } = .2;
    public double ForceAlliedCooperationWeight { get; init; } = .75;
    public int LandingBypassStagingDepth { get; init; } = 3;
    public double LandingBypassProbability { get; init; } = .35;
    public double SiegeAssaultStrengthRatio { get; init; } = 1.2;
    public double SiegeAssaultLossMultiplier { get; init; } = .35;
    public double SiegeNuclearPriority { get; init; } = 1.5;
    public double LandingLandBarrierHpMultiplier { get; init; } = 0;
    public int LandingLandBarrierExtraHp { get; init; } = 200;
    public int SeaControlMaxPlans { get; init; } = 4;
    public int SeaControlPlanningNodes { get; init; } = 8192;
    public int SeaControlCoastalRadius { get; init; } = 4;
    public int SeaControlLandingRadius { get; init; } = 3;
    public int SeaControlBatchSpan { get; init; } = 3;
    public int SeaControlReinforcementRadius { get; init; } = 5;
    public int SeaControlAssemblyRadius { get; init; } = 3;
    public double SeaControlStrengthRatio { get; init; } = 1.25;
    public double SeaControlLandingRatio { get; init; } = 1.25;
    public double SeaControlBorrowShare { get; init; } = .25;
    public double SeaControlRecruitCostWeight { get; init; } = .35;
    public double SeaControlLandDefenseRatio { get; init; } = .8;
    public double SeaControlArrivalLossTolerance { get; init; } = .75;
    public int UnsupportedLandingMinimumUnits { get; init; } = 3;
    public double UnsupportedLandingStrengthRatio { get; init; } = 1.5;
    public double UnsupportedVoyageLossTolerance { get; init; } = .2;
    public double OpportunisticLandingPreference { get; init; } = 240;
    public int LandingBatchSize { get; init; } = 2;
    public int LandingRecruitmentSlots { get; init; } = 1;
    public int LandingChoiceDistanceSlack { get; init; } = 1;
    public int SecondFrontPlanningNodes { get; init; } = 8192;
    public double LandingSecondFrontPreference { get; init; } = 60;
    public double LandingLandBypassPreference { get; init; } = 1;
    public int HealingGatherRadius { get; init; } = 1;
    public int HealingGatherCandidates { get; init; } = 4;
    public int HealingGatherPlanningNodes { get; init; } = 4096;
    public double HealingGatherMaxHealthRatio { get; init; } = .6;
    public double HealingGatherOpportunityWeight { get; init; } = 1;
    public double HealingGatherMovementCost { get; init; } = 4;
    public int RecoveryPreparationRounds { get; init; } = 1;
    public double RecoveryPreparationValueRatio { get; init; } = .75;
    public double RecoveryPreparationWeight { get; init; } = 1;
    public double RecoveryPreservationWeight { get; init; } = .5;
    public int MaritimeFundingPlanningNodes { get; init; } = 4096;
    public int MaritimeLandReserveUnits { get; init; } = 6;
    public double MaritimeLandUrgencyRatio { get; init; } = 1.1;

    private void ValidateOperationalPreferences()
    {
        static void Range(double value, double min, double max, string name)
        {
            if (!double.IsFinite(value) || value < min || value > max)
                throw new InvalidDataException($"AI preference {name} must be in {min}..{max}");
        }

        Range(OperationalFrontWidth, 1, 32, nameof(OperationalFrontWidth));
        Range(OperationalRadius, 1, 6, nameof(OperationalRadius));
        Range(OperationalPlanningNodes, 256, 1000000, nameof(OperationalPlanningNodes));
        Range(ResponsePlanningNodes, 128, 262144, nameof(ResponsePlanningNodes));
        Range(ResponseCandidates, 1, 32, nameof(ResponseCandidates));
        Range(ResponseActions, 1, 128, nameof(ResponseActions));
        Range(LandingIslandSpan, 1, 12, nameof(LandingIslandSpan));
        Range(CombatRecruitBatch, 1, 16, nameof(CombatRecruitBatch));
        Range(ProductionPlanningNodes, 128, 262144, nameof(ProductionPlanningNodes));
        Range(ProductionStep, 1, 16, nameof(ProductionStep));
        Range(DeterministicBatchSize, 1, 64, nameof(DeterministicBatchSize));
        Range(ExpansionRelayDepth, 0, 8, nameof(ExpansionRelayDepth));
        Range(ExpansionRelayRadius, 1, 32, nameof(ExpansionRelayRadius));
        Range(ExpansionRelayNodes, 128, 65536, nameof(ExpansionRelayNodes));
        Range(FortificationPlanningNodes, 128, 65536, nameof(FortificationPlanningNodes));
        Range(FortificationProtectionWeight, 0, 10, nameof(FortificationProtectionWeight));
        Range(FortificationCounterWeight, 0, 10, nameof(FortificationCounterWeight));
        Range(RecruitAttackContinuityWeight, 0, 10, nameof(RecruitAttackContinuityWeight));
        Range(ProtectionPlanningNodes, 128, 65536, nameof(ProtectionPlanningNodes));
        Range(ProtectionCoverRatio, 1, 4, nameof(ProtectionCoverRatio));
        Range(ProtectionValueWeight, 0, 10, nameof(ProtectionValueWeight));
        Range(ProtectionExposureTolerance, .1, 2, nameof(ProtectionExposureTolerance));
        Range(ProtectionOpportunityWeight, 0, 10, nameof(ProtectionOpportunityWeight));
        Range(RecruitHarvestStrengthReference, 1, 10000, nameof(RecruitHarvestStrengthReference));
        Range(RecruitHarvestOutputWeight, 0, 10, nameof(RecruitHarvestOutputWeight));
        Range(RecruitHarvestDurabilityWeight, 0, 10, nameof(RecruitHarvestDurabilityWeight));
        Range(AdvantagePlanningNodes, 128, 65536, nameof(AdvantagePlanningNodes));
        Range(AdvantageDensityRadius, 1, 4, nameof(AdvantageDensityRadius));
        Range(AdvantageEnemyUnitDensity, 0, 10, nameof(AdvantageEnemyUnitDensity));
        Range(AdvantageEnemyPowerDensity, 0, 10000, nameof(AdvantageEnemyPowerDensity));
        Range(AdvantageExpansionPreference, 0, 10, nameof(AdvantageExpansionPreference));
        Range(AdvantageTravelCost, 0, 100, nameof(AdvantageTravelCost));
        Range(AdvantageDelayPenalty, 0, 1, nameof(AdvantageDelayPenalty));
        Range(SiegeReinforceStallTurns, 1, 20, nameof(SiegeReinforceStallTurns));
        Range(SiegeProgressFraction, 0, 1, nameof(SiegeProgressFraction));
        Range(SiegeRecruitPlanningNodes, 128, 65536, nameof(SiegeRecruitPlanningNodes));
        Range(SiegeRecruitOutputWeight, 0, 10, nameof(SiegeRecruitOutputWeight));
        Range(SiegeRecruitDurabilityWeight, 0, 10, nameof(SiegeRecruitDurabilityWeight));
        Range(SiegeRecruitCounterWeight, 0, 10, nameof(SiegeRecruitCounterWeight));
        Range(SiegeRecruitSafeFireWeight, 0, 10, nameof(SiegeRecruitSafeFireWeight));
        Range(CoastalDefenseRadius, 2, 10, nameof(CoastalDefenseRadius));
        Range(CoastalDefenseMaxPlans, 0, 8, nameof(CoastalDefenseMaxPlans));
        Range(CoastalDefensePlanningNodes, 128, 65536, nameof(CoastalDefensePlanningNodes));
        Range(CoastalDefenseStrengthRatio, .1, 10, nameof(CoastalDefenseStrengthRatio));
        Range(CoastalDefensePreference, 0, 10, nameof(CoastalDefensePreference));
        Range(BridgeheadHoldTurns, 1, 10, nameof(BridgeheadHoldTurns));
        Range(BridgeheadPlanningNodes, 128, 65536, nameof(BridgeheadPlanningNodes));
        Range(BridgeheadExpansionPreference, 0, 10, nameof(BridgeheadExpansionPreference));
        Range(LandingRouteToleranceTurns, 0, 30, nameof(LandingRouteToleranceTurns));
        Range(LandingRoutePlanningNodes, 128, 65536, nameof(LandingRoutePlanningNodes));
        Range(RearCommandMode, 0, 2, nameof(RearCommandMode));
        Range(RearDominanceRatio, 1, 100, nameof(RearDominanceRatio));
        Range(RearNationalUnitShare, 0, 1, nameof(RearNationalUnitShare));
        Range(RearIndustryWeight, 0, 100, nameof(RearIndustryWeight));
        Range(RearLegacyDepth, 3, 100, nameof(RearLegacyDepth));
        Range(RearHoldDepth, RearCommandMode == 2 ? RearLegacyDepth + 1 : 4, 200, nameof(RearHoldDepth));
        Range(ProtectionLowHp, 0, 100000, nameof(ProtectionLowHp));
        Range(ProtectionAbsoluteCoverHp, 1, 100000, nameof(ProtectionAbsoluteCoverHp));
        Range(CombatMaxHpTargetWeight, 0, 10, nameof(CombatMaxHpTargetWeight));
        Range(BreakoutPlanningNodes, 256, 262144, nameof(BreakoutPlanningNodes));
        Range(BreakoutWeaknessRatio, 1.01, 10, nameof(BreakoutWeaknessRatio));
        Range(BreakoutThreatReduction, .1, .99, nameof(BreakoutThreatReduction));
        Range(LocalCounterPlanningNodes, 256, 262144, nameof(LocalCounterPlanningNodes));
        Range(SiegeAssaultStallTurns, 1, 50, nameof(SiegeAssaultStallTurns));
        Range(LandBypassStallTurns, 1, 50, nameof(LandBypassStallTurns));
        Range(LandAttackReplanStallTurns, 1, 100, nameof(LandAttackReplanStallTurns));
        Range(LandingDepartureEnemyDistance, 0, 100, nameof(LandingDepartureEnemyDistance));
        Range(ForceCommitmentTurns, 0, 20, nameof(ForceCommitmentTurns));
        Range(ForceLargeClusterUnitThreshold, 2, 1000, nameof(ForceLargeClusterUnitThreshold));
        Range(ForceReinforcementRadius, 1, 30, nameof(ForceReinforcementRadius));
        Range(ForceGuardSeedSpacing, 0, 20, nameof(ForceGuardSeedSpacing));
        Range(ForceAssemblyRadius, 0, 20, nameof(ForceAssemblyRadius));
        Range(ForceMutualSupportTurns, 1, 20, nameof(ForceMutualSupportTurns));
        Range(ForceLandingTravelRatio, .1, 10, nameof(ForceLandingTravelRatio));
        Range(ForceManeuverSlack, 0, 10, nameof(ForceManeuverSlack));
        Range(ForceTaskPowerRatio, .1, 10, nameof(ForceTaskPowerRatio));
        Range(ForceSplitCohesionWeight, 0, 10, nameof(ForceSplitCohesionWeight));
        Range(ForceGarrisonPowerFraction, 0, 1, nameof(ForceGarrisonPowerFraction));
        Range(ForceProgressWeight, 0, 5, nameof(ForceProgressWeight));
        Range(ForceRecruitDeficitWeight, 0, 5, nameof(ForceRecruitDeficitWeight));
        Range(ForceAlliedCooperationWeight, 0, 5, nameof(ForceAlliedCooperationWeight));
        Range(LandingBypassStagingDepth, 1, 100, nameof(LandingBypassStagingDepth));
        Range(LandingBypassProbability, 0, 1, nameof(LandingBypassProbability));
        Range(SiegeAssaultStrengthRatio, .1, 10, nameof(SiegeAssaultStrengthRatio));
        Range(SiegeAssaultLossMultiplier, .01, 1, nameof(SiegeAssaultLossMultiplier));
        Range(SiegeNuclearPriority, 1, 10, nameof(SiegeNuclearPriority));
        Range(LandingLandBarrierHpMultiplier, 0, 100, nameof(LandingLandBarrierHpMultiplier));
        Range(LandingLandBarrierExtraHp, 0, 100000, nameof(LandingLandBarrierExtraHp));
        Range(SeaControlMaxPlans, 0, 16, nameof(SeaControlMaxPlans));
        Range(AttackOpportunityWeight, 0, 10, nameof(AttackOpportunityWeight));
        Range(EliminationRadius, 0, 8, nameof(EliminationRadius));
        Range(EliminationMaxPlans, 0, 16, nameof(EliminationMaxPlans));
        Range(EliminationPlanningNodes, 256, 262144, nameof(EliminationPlanningNodes));
        Range(EliminationPreference, 0, 1000, nameof(EliminationPreference));
        Range(EliminationStallTurns, 1, 100, nameof(EliminationStallTurns));
        Range(AttackRiskAcceptanceRatio, 0, 5, nameof(AttackRiskAcceptanceRatio));
        Range(AttackOpportunityNodes, 0, 262144, nameof(AttackOpportunityNodes));
        Range(CombatStrikeCandidates, 0, 16, nameof(CombatStrikeCandidates));
        Range(CombatStrikePlanningNodes, 0, 262144, nameof(CombatStrikePlanningNodes));
        Range(CombatRecruitPreference, 0, 100, nameof(CombatRecruitPreference));
        Range(CombatEquivalentOutputRatio, 0, 1, nameof(CombatEquivalentOutputRatio));
        Range(CombatRecruitLossTolerance, 0, 1, nameof(CombatRecruitLossTolerance));
        Range(SeaControlPlanningNodes, 256, 262144, nameof(SeaControlPlanningNodes));
        Range(SeaControlCoastalRadius, 1, 8, nameof(SeaControlCoastalRadius));
        Range(SeaControlLandingRadius, 1, 8, nameof(SeaControlLandingRadius));
        Range(SeaControlBatchSpan, 1, 8, nameof(SeaControlBatchSpan));
        Range(SeaControlReinforcementRadius, 1, 16, nameof(SeaControlReinforcementRadius));
        Range(SeaControlAssemblyRadius, 0, 8, nameof(SeaControlAssemblyRadius));
        Range(SeaControlStrengthRatio, .1, 10, nameof(SeaControlStrengthRatio));
        Range(SeaControlLandingRatio, .1, 10, nameof(SeaControlLandingRatio));
        Range(SeaControlBorrowShare, 0, 1, nameof(SeaControlBorrowShare));
        Range(SeaControlRecruitCostWeight, 0, 10, nameof(SeaControlRecruitCostWeight));
        Range(SeaControlLandDefenseRatio, .1, 10, nameof(SeaControlLandDefenseRatio));
        Range(SeaControlArrivalLossTolerance, .1, 2, nameof(SeaControlArrivalLossTolerance));
        Range(UnsupportedLandingMinimumUnits, 1, 32, nameof(UnsupportedLandingMinimumUnits));
        Range(UnsupportedLandingStrengthRatio, .1, 10, nameof(UnsupportedLandingStrengthRatio));
        Range(UnsupportedVoyageLossTolerance, 0, 1, nameof(UnsupportedVoyageLossTolerance));
        Range(OpportunisticLandingPreference, 0, 1000, nameof(OpportunisticLandingPreference));
        Range(LandingBatchSize, 1, AREA_TROOP_LIMIT, nameof(LandingBatchSize));
        Range(LandingRecruitmentSlots, 0, AREA_TROOP_LIMIT - 1, nameof(LandingRecruitmentSlots));
        Range(LandingChoiceDistanceSlack, 0, 8, nameof(LandingChoiceDistanceSlack));
        Range(SecondFrontPlanningNodes, 256, 262144, nameof(SecondFrontPlanningNodes));
        Range(LandingSecondFrontPreference, 0, 1000, nameof(LandingSecondFrontPreference));
        Range(LandingLandBypassPreference, 0, 10, nameof(LandingLandBypassPreference));
        Range(HealingGatherRadius, 1, 3, nameof(HealingGatherRadius));
        Range(HealingGatherCandidates, 0, 16, nameof(HealingGatherCandidates));
        Range(HealingGatherPlanningNodes, 256, 262144, nameof(HealingGatherPlanningNodes));
        Range(HealingGatherMaxHealthRatio, .01, 1, nameof(HealingGatherMaxHealthRatio));
        Range(HealingGatherOpportunityWeight, 0, 10, nameof(HealingGatherOpportunityWeight));
        Range(HealingGatherMovementCost, 0, 100, nameof(HealingGatherMovementCost));
        Range(RecoveryPreparationRounds, 0, 3, nameof(RecoveryPreparationRounds));
        Range(RecoveryPreparationValueRatio, 0, 10, nameof(RecoveryPreparationValueRatio));
        Range(RecoveryPreparationWeight, 0, 10, nameof(RecoveryPreparationWeight));
        Range(RecoveryPreservationWeight, 0, 10, nameof(RecoveryPreservationWeight));
        Range(MaritimeFundingPlanningNodes, 256, 262144, nameof(MaritimeFundingPlanningNodes));
        Range(MaritimeLandReserveUnits, 1, 32, nameof(MaritimeLandReserveUnits));
        Range(MaritimeLandUrgencyRatio, .1, 10, nameof(MaritimeLandUrgencyRatio));
        Range(DefenceEnterRisk, .001, 10, nameof(DefenceEnterRisk));
        Range(DefenceExitRisk, 0, DefenceEnterRisk, nameof(DefenceExitRisk));
        Range(DefenceStrengthRatio, .1, 10, nameof(DefenceStrengthRatio));
        Range(BudgetPressureWeight, 0, 10, nameof(BudgetPressureWeight));
        Range(BudgetProgressWeight, 0, 10, nameof(BudgetProgressWeight));
        Range(BudgetStallWeight, 0, 10, nameof(BudgetStallWeight));
        Range(BudgetDifficultyWeight, 0, 10, nameof(BudgetDifficultyWeight));
        Range(ReinforceResistanceRatio, .1, 10, nameof(ReinforceResistanceRatio));
        Range(BudgetSaveDelayPenalty, 0, 1, nameof(BudgetSaveDelayPenalty));
        Range(PlanSwitchMargin, 0, 10, nameof(PlanSwitchMargin));
        Range(PlanReinforcementShare, 0, 1, nameof(PlanReinforcementShare));
        Range(OperationalInfluenceShare, 0, 1, nameof(OperationalInfluenceShare));
        foreach (double weight in new[]
        {
            OffensivePreference,
            DefensivePreference,
            HoldGroundPreference,
            ConcentrationPreference,
            RetreatPreference,
            FutureRiskWeight,
            ContinuationWeight,
            RetreatProductionRiskWeight
        }

        )
            Range(weight, 0, 10, "operational preference weight");
        Range(OperationalLossTolerance, .01, 1, nameof(OperationalLossTolerance));
        Range(OperationalMinimumGuard, 1, 4, nameof(OperationalMinimumGuard));
        Range(ProtectedIncomeTurns, 1, 20, nameof(ProtectedIncomeTurns));
        foreach (double weight in new[]
        {
            OperationalDemandBase,
            OperationalDemandCap,
            OperationalAttackBonus,
            OperationalApproachBonus,
            OperationalRecruitCap,
            OperationalDurabilityWeight,
            OperationalHarvestMultiplier,
            ProtectedProductionWeight,
            ResponsePowerWeight
        }

        )
            Range(weight, 0, 1000, "operational valuation coefficient");
    }
}
