"""拿同一串随机操作喂 board_sim.py 和脚本控制模式（ScriptBoard），逐步比对应答和状态。
用法：python compare.py <board_sim.py> <selftest.exe> <工作目录> [组数]"""
import importlib.util, json, os, random, subprocess, sys, types
sys.stdout.reconfigure(encoding="utf-8")
sim, exe, work, groups = sys.argv[1], sys.argv[2], sys.argv[3], int(sys.argv[4]) if len(sys.argv) > 4 else 30
try: import serial
except ImportError: sys.modules["serial"] = types.ModuleType("serial")
spec = importlib.util.spec_from_file_location("board_sim", sim); bs = importlib.util.module_from_spec(spec); spec.loader.exec_module(bs)
clock = [1000.0]
bs.time = types.SimpleNamespace(monotonic=lambda: clock[0], strftime=lambda f: "", sleep=lambda s: None)
steps = bad = 0
for g in range(groups):
    rnd = random.Random(g); ops = []
    for _ in range(600):
        k = rnd.random()
        if k < .12:
            c = {}
            for key, vals in dict(mode=["pump", "manual"], step=[0, 60, 300, 900], interval_ms=[50, 100, 200], bubble_per_sec=[0, 2, 5.5], adc=[0, 262, 20000, 40000],
                    move_adc=[0, 5000], pop_adc=[0, 15000, 21000], reseat_adc=[0, 9000], relay_offline=[True, False, False], relay_write_fail=[True, False, False],
                    supply_bit=[0, 0, 4], vent_bit=[1, 1, 5], hyd_step=[0, 3000], leak=[0, 25, 400], hyd_leak=[0, 400], relay_reset_seq=[1, 2, 3], pump_no_fg=[True, False],
                    pump_full_rpm=[3000, 6000], pump_tank_l=[.5, 2], pump_leak=[0, .02], pump_p_cmd=[1, 0], pump_q_cmd=[3, 4]).items():
                if rnd.random() < .15: c[key] = rnd.choice(vals)
            ops.append(("C", json.dumps(c)))
        elif k < .5: ops.append(("T", repr(rnd.choice([.05, .1, .25, .3, 1.0]))))
        else:
            cmd = rnd.choice(list(range(1, 0x11)) + [0x11, 0x33, 0x44, 0x99] + [0x1200 | rnd.choice([0, 1, 2, 4, 8, 0x0A, 0x7F, 0xFF])] * 6 + [0x3100, 0x3101, 0x3102, 0x3200 | rnd.randrange(256)] * 2)
            ops += [("X", str(cmd)), ("T", "0.05")]
    d = os.path.join(work, "g%d" % g); os.makedirs(d, exist_ok=True)
    with open(os.path.join(d, "ops.txt"), "w") as f: f.write("\n".join(" ".join(o) for o in ops))
    a = types.SimpleNamespace(port="COM9", control=os.path.join(d, "py_control.json"), status=os.path.join(d, "py_status.json"), mode="pump", step=900, interval_ms=100, bubble_per_sec=0.0, initial_adc=0, pop_adc=0, reseat_adc=0)
    clock[0] = 1000.0; b = bs.BoardSim(a); mine = []
    for op, arg in ops:
        r = "-"
        if op == "C":
            with open(a.control, "w") as f: f.write(arg)
            b.reload_control()
        elif op == "T": clock[0] += float(arg); b.step_pressure(); b.step_pump()
        else: r = b.handle(int(arg)).hex(" ").upper()
        mine.append([r, b.relay_bits, b.adc, b.hyd_adc, b.bubble_count, b.pump_flow, b.pump_rpm(), "%.3f" % b.pump_kpa, "%.3f" % b.pump_lpm])
    subprocess.run([exe, "--replay", os.path.join(d, "ops.txt"), d], check=True)
    theirs = [l.split("|") for l in open(os.path.join(d, "cs.txt"), encoding="utf-8").read().splitlines()]
    for i, (m, t) in enumerate(zip(mine, theirs)):
        steps += 1
        same = all(str(x) == y or (j >= 7 and abs(float(x) - float(y)) < .002) for j, (x, y) in enumerate(zip(m, t)))
        if not same:
            bad += 1
            if bad <= 8: print("第 %d 组第 %d 步 %s\n   py %s\n   cs %s" % (g, i, " ".join(ops[i]), m, t))
            break
print("比对 %d 步，不一致的组 %d / %d" % (steps, bad, groups)); sys.exit(1 if bad else 0)
