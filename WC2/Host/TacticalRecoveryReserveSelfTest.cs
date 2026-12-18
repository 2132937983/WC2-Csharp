using WC2.AI;

namespace WC2;

internal static class TacticalRecoveryReserveSelfTest
{
    internal static int Run(TacticalSnapshot template)
    {
        int checks = 0;
        void Check(bool condition,string message)
        {
            if(!condition) throw new InvalidOperationException("Recovery preparation: " + message);
            checks++; Console.WriteLine("PASS " + message);
        }
        var definition = new ArmyDef { id=985000,hp=200,movement=3,minAttack=10,maxAttack=10 };
        armydef_internal.SetDefaultCombatProfile(definition.combat.attack);
        armydef_internal.SetDefaultCombatProfile(definition.combat.counter);
        var elite = new TacticalUnit(500,0,definition,35,200,3,true,0,0,0,2,0,400,0,0);
        var weak = elite with { Key=501,Slot=1,Hp=10,MaxHp=50,Value=30,
            Definition=new ArmyDef { id=985001,hp=50,movement=2,minAttack=1,maxAttack=1 } };
        var enemy = elite with { Key=502,Hp=100,MaxHp=100,Defence=0 };
        var sites = new[] {
            new TacticalArea(0,0,1,true,false,false,0,0,NORMAL,NO_INSTALLATION,0,0,0,[1],[elite,weak]),
            new TacticalArea(1,1,2,true,false,false,100,0,NORMAL,NO_INSTALLATION,0,0,0,[0],[enemy]) };
        var healing = new TacticalCard(985100,0,0,elite.Key,AiSpend.Enhancement,180,80,-1,0,-1,100,
            NO_CONSTRUCTION,NO_INSTALLATION,HealingProfile:new(100,true,true),Repeatable:false);
        var board = template with { Country=0,Alliance=1,Areas=sites,Money=100,Industry=60,MoneyIncome=100,IndustryIncome=45,
            AdaptivePlanning=true,PostAttackPlanning=true,Campaign=null,RecoveryReserve=null,
            Countries=[new(0,"own",1,DEFEAT_TYPE.CORE),new(1,"enemy",2,DEFEAT_TYPE.CORE)],
            Cards=[],RecoveryOptions=[new(healing,1)], Policy=template.Policy with { ReserveFraction=0,EmergencyReserveFraction=0 } };
        var reserve = TacticalRecoveryReserve.Resolve(board);
        board=board with { RecoveryReserve=reserve };
        Check(reserve?.Option!=null && reserve.Money==80 && reserve.Industry==35,
            "near-term recovery reserves only the money and industry missing after the expected next income");
        var purchase = healing with { Id=985101,HealingProfile=null,Category=AiSpend.Reinforcement,Money=0,Industry=30 };
        var budget = new AiBudgetState();
        Check(!budget.Allows(purchase,board,false) && budget.Allows(purchase,board,true),
            "optional purchases preserve recovery funds while immediate combat emergencies remain affordable");
        Check(budget.Allows(purchase with { Industry=20 },board,false),
            "a purchase fitting beside the recovery commitment is not blocked");
        Check(budget.Allows(purchase with { Category=AiSpend.Construction,Industry=40,IndustryGain=20 },board,false),
            "a productive investment may spend reserve when its verified next income covers the same recovery date");
        var proposal = new TacticalProposal(AiAction.Card,0,0,0,-1,1000,"important battle",purchase);
        Check(reserve.Influence(board,proposal).Score < proposal.Score && reserve.Influence(board,proposal).Score > 0,
            "using recovery funds has a finite opportunity cost rather than an absolute veto on a valuable battle");
        Check(reserve.AtRiskValue(elite)>reserve.AtRiskValue(weak)*5,
            "preservation follows invested value and restored combat capability rather than treating every wounded unit alike");
        var foreign = TacticalDefinitions.Copy(definition); foreign.id=999999;foreign.name="unrelated custom unit";
        Check(TacticalRecoveryReserve.RestoredValue(elite,healing.HealingProfile)
            ==TacticalRecoveryReserve.RestoredValue(elite with { Definition=foreign },healing.HealingProfile),
            "recovery valuation is invariant under faction-independent unit IDs and names");
        Check(TacticalRecoveryReserve.Resolve(board with { RecoveryOptions=[new(healing,2)] })?.Option==null,
            "distant cooldowns do not make the AI hoard for recovery outside its configured horizon");
        Check(TacticalRecoveryReserve.Resolve(board with { Areas=sites.Select(a=>a.Id==0?a with { Units=[weak] }:a).ToArray() })?.Option==null,
            "low-value damage alone does not reserve a high-cost recovery purchase");
        Check(TacticalRecoveryReserve.Resolve(board with { Areas=sites.Select(a=>a.Id==0?a with { Recovery=200 }:a).ToArray() })?.Option==null,
            "passive recovery before the quoted date removes the need to save for a redundant heal");
        Check(TacticalRecoveryReserve.Resolve(board with { Money=0,Industry=0,MoneyIncome=0,IndustryIncome=0 })?.Option==null,
            "an unattainable recovery date does not immobilize the treasury");
        Check(TacticalRecoveryReserve.Resolve(board with { Areas=sites.Select(a=>a.Id==1?a with { Units=[] }:a).ToArray() })?.Option==null,
            "a quiet region has no combat recovery commitment merely because its troops are wounded");
        Check(TacticalRecoveryReserve.Resolve(board with { AdaptivePlanning=false })==null,
            "legacy and earlier tactical engines do not acquire v5 recovery preparation");
        var readyBoard = board with { Money=200,Industry=100,RecoveryOptions=[new(healing,0)],Cards=[] };
        var readyBattle = TacticalCombatPlanner.Plan(readyBoard with { Areas=sites.Select(a=>a.Id==0
            ? a with { Units=[elite with { Hp=35 }] } : a).ToArray() }, [0], new double[2], new(),
            100000, CancellationToken.None).FirstOrDefault();
        Check(readyBattle?.Sequence?.Commands.Any(c=>c.Card?.Id==healing.Id)==true,
            "a ready recovery quote remains usable in combat even when card candidate retention trimmed the ordinary card list");
        var payable = board with { Money=200,Industry=100,Cards=[healing],RecoveryOptions=[new(healing,0)] };
        var healed = TacticalProposalProjection.Apply(payable,proposal with { Card=healing,UnitKey=elite.Key },
            new(payable,CancellationToken.None,100000));
        Check(healed!=null && healed.RecoveryOptions.Length==0 && TacticalRecoveryReserve.Resolve(healed)==null,
            "spending a cooldown-limited recovery capability removes its quotes at every site in the projected sequence");
        return checks;
    }
}
