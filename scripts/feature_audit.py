#!/usr/bin/env python3
"""3.8 LIVE behavior-consistency audit inventory (source-visible version, no official live client run).

Grades:
 A official evidence confirmed consistent
 B partially consistent (core official config/protocol evidence, incomplete rules/closure)
 C self-simulated/hardcoded/simplified implementation
 D interface exists but business not implemented (default/echo/fixed success/only one state field)
 E insufficient official evidence to judge
"""
import json, re, glob, collections, pathlib, sys
ROOT = pathlib.Path(__file__).resolve().parent.parent

# id: (domain, grade, topic, note)
H = {
 # Login / identity / session / protocol (14 handlers)
 111: ("login", "B", "111 key handshake", "h5n=2/Z4n fields match 3.8 client contract; official server key lifecycle unverified"),
 103: ("login", "B", "103 login token bind", "official request/response fields; token/account backend is custom /api/login"),
 101: ("login", "C", "101 create character", "starter role 1402/items/weapon hardcoded"),
 105: ("login", "B", "105 enter world", "session/account validation + official pushes; push content depends incomplete systems"),
 107: ("login", "B", "107 reconnect", "resumes mail/quest snapshots; not live-client verified"),
 1650: ("login", "D", "heartbeat", "empty no-op handler"),
 29438: ("role", "C", "role detail", "partial fields; final attributes = base*growth only"),
 22437: ("role", "C", "role list", "minimal list; missing official progression data"),
 22639: ("role", "C", "role favor/list", "mostly empty derived fields"),
 29283: ("role", "C", "role attributes", "base*growth only; no weapon/echo/skill/chain/buff"),
 17152: ("role", "C", "role breach", "cost nextLv*5000 hardcoded"),
 25868: ("role", "C", "skill upgrade", "max 10 / cost 100*(lv+1) / skill points=role level hardcoded"),
 17360: ("role", "B", "role level up", "uses official role exp/level tables; Save ignored"),
 17339: ("role", "C", "resonance chain", "max 6 / cost 50003*1000*(chain+1) hardcoded"),
 # Inventory / exchange (15 handlers incl. two loop registrations)
 17423: ("inventory", "B", "17423 inventory list", "real saved items; subset of protocol fields; single-stack model"),
 22706: ("inventory", "B", "22706 inventory view", "real saved items; alternate subset"),
 25405: ("inventory", "C", "25405 bag gift preview", "arbitrary first 30 inventory entries"),
 16256: ("inventory", "B", "16256 exchange list", "reads official itemexchangecontent; Exs/yxs semantics unverified"),
 16929: ("inventory", "C", "16929 exchange execute", "requires custom data/exchange_costs.json; disabled otherwise"),
 15211: ("inventory", "C", "15211 use item", "deducts item; no official effect executor"),
 26576: ("inventory", "C", "26576 destroy preview", "client-count heuristic; official preview formula absent"),
 17570: ("inventory", "C", "17570 destroy item", "whole-stack heuristic only"),
 28901: ("inventory", "C", "28901 weapon list", "simplified/guessed fields"),
 24954: ("inventory", "C", "24954 phantom list", "minimal fields / empty arrays"),
 17597: ("inventory", "C", "17597 bag state", "custom bagState structure"),
 21324: ("inventory", "D", "21324 bag state reply", "fixed BEs=0"),
 15779: ("inventory", "D", "15779 item action ack", "fixed G9n=0"),
 26395: ("inventory", "D", "26395 item action ack", "fixed G9n=0"),
 29332: ("inventory", "D", "29332 role gift", "fixed Q4n=1 (disabled)"),
 # Gacha (4)
 25069: ("gacha", "C", "25069 gacha info", "hardcoded pools 38 list/time windows/rate text; merged config"),
 21264: ("gacha", "D", "21264 pool detail", "lvs empty array"),
 29160: ("gacha", "D", "29160 switch pool", "only stores lastPoolId"),
 19232: ("gacha", "C", "19232 draw", "hardcoded rates/pity/pool maps, global 4-star candidates, no 4-star UP, Save ignored"),
 # Mail (4)
 20227: ("mail", "B", "20227 read mail", "official client state bits/error codes; custom mail config; Save ignored"),
 15409: ("mail", "B", "15409 take attachment", "all-or-nothing precheck + stack simulation; Save ignored"),
 20816: ("mail", "B", "20816 favorite mail", "bit2 semantics from client; Save ignored"),
 23960: ("mail", "B", "23960 delete mail", "client contract collection; Save ignored"),
 # Quest (16)
 21759: ("quest", "B", "21759 submit node", "official quest tables + tree engine; approximated node semantics/conditions; save rollback"),
 17608: ("quest", "B", "17608 submit awake node", "ChildQuest type checked; Awake condition type not enforced; save rollback"),
 26774: ("quest", "B", "26774 track quest", "official B5n/fHn fields; save rollback"),
 25878: ("quest", "B", "25878 recall track", "fixed to official LM0 field; save rollback"),
 16174: ("quest", "B", "16174 focus quest", "focus stored/pushed; save rollback"),
 15853: ("quest", "B", "15853 cancel focus", "focus cleared/pushed; save rollback"),
 25258: ("quest", "B", "25258 accept focus wait", "starts READY quest; save rollback"),
 23749: ("quest", "C", "23749 deter flag", "custom bool state; official rule unverified"),
 28280: ("quest", "C", "28280 red dot", "stores redDots map; no official red-dot condition computation"),
 27030: ("quest", "B", "27030 give up", "state deleted + tree removed; save rollback"),
 15909: ("quest", "C", "15909 QuestFailed sneak report", "official QuestFailed node/error codes; stores sneak bool, exact server effect unverified"),
 17217: ("quest", "D", "17217 recall accept/advance", "fixed success"),
 19428: ("quest", "D", "19428 recall NPC move end", "fixed success"),
 23000: ("quest", "D", "23000 quest resource confirm", "fixed success"),
 29936: ("quest", "D", "29936 abandon failed node", "fixed success"),
 18051: ("quest", "D", "18051 request abandon failed node", "fixed success"),
 # Weapon (8)
 19242: ("weapon", "B", "19242 weapon level up", "official weapon level/exp tables; unknown material silently skipped; Save ignored"),
 16833: ("weapon", "B", "16833 weapon breach", "uses weaponbreach table; material/stage validation incomplete; Save ignored"),
 17476: ("weapon", "B", "17476 weapon resonance", "weaponreson cost table; spends materials before gold check; Save ignored"),
 21385: ("weapon", "B", "21385 equip weapon", "owned weapon/role validation; custom slot0->1; Save ignored"),
 16426: ("weapon", "C", "16426 weapon skin equip", "custom weaponSkin record; ownership heuristic"),
 25017: ("weapon", "C", "25017 weapon skin check", "ownership check only"),
 28824: ("weapon", "C", "28824 weapon skin list", "simplified skin list fields"),
 18527: ("weapon", "D", "18527 weapon interact", "fixed Q4n=0"),
 # Phantom (18)
 25666: ("phantom", "B", "25666 phantom upgrade", "official phantom exp/level tables + quality cap; Save ignored"),
 25608: ("phantom", "B", "25608 equip phantom", "owned role/phantom + slot 1..5; custom equipped map; Save ignored"),
 25130: ("phantom", "C", "25130 auto equip", "rarity/level sort heuristic"),
 25622: ("phantom", "C", "25622 main prop polish", "uniform random prop; no weights/cost rules"),
 27747: ("phantom", "C", "27747 refine phantom", "marks discarded + generic counts only"),
 26204: ("phantom", "C", "26204 identify phantom", "flags/count only; no real identification rule"),
 21223: ("phantom", "C", "21223 vice prop polish", "uniform random props; no rarity/slot/weight/lock rules"),
 17121: ("phantom", "C", "17121 batch main polish", "random props"),
 17463: ("phantom", "C", "17463 calabash absorb", "uses calabash reward table but rarity*10 fallback heuristic"),
 27203: ("phantom", "C", "27203 batch refine", "only increments refined count up to 5"),
 22400: ("phantom", "B", "22400 phantom skin equip", "validates phantomcustomizeitem ownership; Save ignored"),
 27489: ("phantom", "B", "27489 calabash skin equip", "skin ownership validation; Save ignored"),
 20817: ("phantom", "B", "20817 calabash skin list", "reads config + ownership; Save ignored"),
 24025: ("phantom", "C", "24025 phantom manage list", "derived simplified list"),
 20767: ("phantom", "C", "20767 phantom lock/discard", "simple flag toggle"),
 21039: ("phantom", "C", "21039 batch lock/discard", "simple batch flags"),
 27251: ("phantom", "C", "27251 phantom manage config", "stores arbitrary config blob"),
 29403: ("phantom", "C", "29403 gift preview", "returns all owned phantoms, not official gift rule"),
 # Shop / Social / World / Dungeon (23)
 29540: ("shop", "B", "29540 all shops", "official shopfixed rows; daily reset uses UTC not verified official timezone"),
 17187: ("shop", "B", "17187 one shop", "official shopfixed rows; daily state custom"),
 28078: ("shop", "B", "28078 buy", "official price/limit rows; duplicate-role compensation incomplete; Save ignored; UTC reset"),
 22235: ("shop", "D", "22235 monthly card status", "read-only custom state; purchase/claim missing"),
 23383: ("social", "C", "23383 friend list", "custom social JSON; no official friend lifecycle"),
 19323: ("social", "C", "19323 friend action", "add/remove only; no mutual/request rules"),
 20338: ("social", "D", "20338 chat history", "fixed empty response"),
 22649: ("social", "D", "22649 battle pass state", "fixed false/0/empty fields"),
 21361: ("social", "C", "21361 paid goods list", "custom list; duplicate-item loop bug"),
 18731: ("social", "C", "18731 rogue buff list", "takes first 6 config rows / first 4 entries heuristic"),
 22643: ("world", "B", "22643 scene query", "returns saved scene id only"),
 22737: ("world", "C", "22737 area change", "writes arbitrary areaId with no existence/unlock check"),
 17907: ("world", "C", "17907 teleport", "increments count only"),
 19745: ("world", "C", "19745 teleport reset", "sets position to origin"),
 16184: ("world", "C", "16184 explore progress", "OPs=exploredAreas count, Sps fixed false; not real exploration rate"),
 27457: ("world", "C", "27457 save position/role", "trusts client pos/rotation and role ownership only"),
 23144: ("world", "C", "23144 set formation", "stores arbitrary team array with length <=10 only"),
 27225: ("world", "D", "27225 navigation", "empty array fixed"),
 17415: ("dungeon", "C", "17415 enter dungeon", "checks config id/records curInstId only; no unlock/stamina/team"),
 25904: ("dungeon", "C", "25904 settle", "entry+300ms cooldown only; random global dropunit rewards/random score"),
 18872: ("dungeon", "C", "18872 leave dungeon", "only clears curInstId"),
 20682: ("dungeon", "D", "20682 retry", "only returns current instId / fixed success"),
 25485: ("dungeon", "C", "25485 dungeon reward claim", "records claimed ids; no reward grant"),
}
# Skeleton-only protocol requests (all handler_plan entries without a dedicated handler)
def real_handlers():
    out = set()
    for p in glob.glob(str(ROOT / 'src/Services/*.cs')):
        s = open(p, encoding='utf-8').read()
        out |= {int(m.group(1)) for m in re.finditer(r'd\.Register\((\d+)', s)}
    out |= {15779, 26395}  # InventoryService loop registration
    return out

def main():
    nd = json.load(open(ROOT / 'data/netdef.json'))
    plan = json.load(open(ROOT / 'data/handler_plan.json'))
    real = real_handlers()
    plan_ids = {int(p['reqId']) for p in plan if p.get('reqId') and p.get('rspId')}
    missing = sorted(real - set(H)); extra = sorted(set(H) - real)
    assert not missing and not extra, f"mapping mismatch missing={missing} extra={extra}"
    assert len(real) == 102 and len(plan_ids) == 1324 and len(nd['requestIds']) == 1324
    grades = collections.Counter(v[1] for v in H.values())
    domains = collections.defaultdict(collections.Counter)
    for rid, (dom, g, _, _) in H.items(): domains[dom][g] += 1
    out = {
        'generatedFrom': 'source audit at HEAD + data/netdef.json + data/handler_plan.json',
        'baselineRule': '3.8 LIVE is the only target; Zigrika lts is reference only; no live 3.8 client was executed for this audit',
        'counts': {
            'protocolRequestMappings': len(plan_ids),
            'runtimeHandlers': len(plan_ids),
            'dedicatedHandlers': len(real),
            'skeletonOnlyHandlers': len(plan_ids - real),
            'dedicatedBusinessHandlersWithLogic': sum(1 for v in H.values() if v[1] in 'ABC'),
            'dedicatedInterfaceOnlyD': grades['D'],
            'pureSkeletonD': len(plan_ids - real),
        },
        'gradesDedicated': dict(grades),
        'gradesAllProtocolRequests': {**{k: grades.get(k, 0) for k in 'ABCDE'}, 'D': grades['D'] + len(plan_ids - real)},
        'ratios': {
            'A_dedicated_pct': round(100.0 * grades.get('A', 0) / len(real), 2),
            'A_all_protocol_pct': round(100.0 * grades.get('A', 0) / len(plan_ids), 2),
            'A_plus_B_dedicated_pct': round(100.0 * (grades.get('A', 0) + grades.get('B', 0)) / len(real), 2),
            'dedicated_coverage_all_protocol_pct': round(100.0 * len(real) / len(plan_ids), 2),
            'skeleton_share_pct': round(100.0 * len(plan_ids - real) / len(plan_ids), 2),
        },
        'byDomain': {k: dict(v) for k, v in sorted(domains.items())},
        'handlers': {str(k): {'domain': v[0], 'grade': v[1], 'topic': v[2], 'note': v[3]} for k, v in sorted(H.items())},
    }
    print(json.dumps(out['counts'], ensure_ascii=False))
    print('gradesDedicated', out['gradesDedicated'], 'ratios', out['ratios'])
    print('byDomain', out['byDomain'])
    json.dump(out, open(ROOT / 'data/feature_audit_3_8.json', 'w', encoding='utf-8'), ensure_ascii=False, indent=1)
    return out

if __name__ == '__main__':
    main()
