#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""数采板模拟器：占一个串口，按协议应答上位机的每一条命令。没有界面，起停就是起停进程。

协议出处：docs/Files/基于STM32和AD7606的高精度实时数采器设计说明V2.0.docx 表1 + 表2。
传感器、读继电器、查气泵状态是单字节操作码，写继电器和气泵启停 / 设流量是两字节，单独的 00 不应答，
0x11 后面紧跟别的字节（11 00）不应答（现场板子就是这样）。应答高字节在前：
计数清零 0x10 回 1 字节，其他回 2 字节（0x09 回 2 字节，docx 写 1 字节是笔误），见 docs/数采板通信协议.md。
下表的命令码是本程序内部的编号：

    命令码       发出去的字节   含义                              回什么
    2/5/6/7     02 …          压力通道（量程 1/2.5/6/16 MPa）     当前压力的 ADC 原始值
    4           04            位移计（开启高度，量程 5mm）        控制文件里的 move_adc
    8           08            液压压力（压差传感器）              当前液压的 ADC 原始值
    9           09            光电（气泡）计数                    当前累计个数，2 字节
    16          10            气泡计数清零                        00，并把计数归零
    17          11            读继电器状态                        11 <bit位>
    4608+bits   12 xx         写继电器控制                        12 <bit位>（原样回显）
    12544+x     31 01 / 31 00 气泵启动 / 停止                     31 <受理那一刻的 PWM_EN>（启动回 00）
    12800+x     32 xx         气泵设定流量 0~100                  32 <当前流量>（超过 100 按 100）
    51          33            气泵查询状态                        33 <STAT> <RPM_H> <RPM_L>
    pump_p_cmd  01（默认）     气泵气路压力                        当前气路压力的 ADC 原始值
    pump_q_cmd  03（默认）     气泵出口流量（流量计）              当前流量的 ADC 原始值

bit0~bit4 = DY1~DY5、bit5 = DY6、bit6 = DY8（没有 DY7），1=导通 0=断开。各路分工跟 seed-relay 一致，控制文件可改：
supply_bit 校验给压（默认 0=DY1）、vent_bit 校验泄压（1=DY2）、clamp_bit 液压输出（2=DY3）、return_bit 液压回油（3=DY4）。

压力怎么变由控制文件里的 mode 决定：
    pump    给压那一路导通 = 电动泵通电，压力按 step 每 interval_ms 上升；
            泄压那一路导通按同样步长下降；两路都断开压力保持。自动校验那条路全程不用人插手。
液压压力两种 mode 都一样：液压输出导通按 hyd_step 上升，回油导通按 hyd_step 下降，都断开保持不变。
leak / hyd_leak：泄压 / 回油没开时校验压力 / 液压压力每格漏掉多少 AD，给压时一样漏（默认 0 = 不漏），用来验自动补压。
    manual  压力取控制文件里的 adc。手动校验那条路由测试程序自己写波形，
            "手动泵一下一下压""起跳后只回落到回座压力"这些形状都能造。

气泵（TGU0352-5D2-X，docs/气泵TGU0352.md）是另一条独立气路，跟上面的校验压力互不影响：
    启动：200 ms 后 PWM_EN 才拉高（回包里是 00）；停止：PWM_EN 立刻拉低，200 ms 后断电。
    转速 = pump_full_rpm × (1 − 占空比)，占空比 = min(流量, 99)%（流量越大越慢）。
    泵往 pump_tank_l 升的容器里打气，出口流量按说明书的压力-流量曲线 × 转速比例，
    容器按 pump_leak（L/min 每 kPa）往外漏，所以压力会停在打进 = 漏出的那一点。
    气路压力按 0~pump_p_full_kpa kPa 对 0~10V、流量按 0~pump_q_full_lpm L/min 对 0~10V 折成 ADC。
    pump_no_fg=true 模拟黄线断开：照样打气，但转速报 0、STAT 的「有脉冲」位为 0。
    STAT 的「参数越界」设过大于 100 的流量就置位，下一次设合法流量时清掉（docx 没写什么时候清，这是模拟器的假定）。

控制文件（测试程序写、模拟器读）和状态文件（模拟器写、测试程序读）都是 JSON，
默认落在本文件同目录。控制文件每收一条命令前重读一次，改了立刻生效、不用重启。
"""
import argparse
import bisect
import json
import os
import sys
import time

import serial

ADC_FULL_SCALE = 32767          # 采集器满量程，ISensor 按 range 折算成压力
CMD_RELAY_READ = 0x11           # single byte; sensor_list.ch1 stores 4352 (0x1100), the host sends the high byte only
CMD_RELAY_WRITE_LO = 0x1200     # 4608
CMD_RELAY_WRITE_HI = 0x12FF
CMD_MOVEMENT = 4               # 位移计，Utilitys.BSend_move = { 0x00, 0x04 }
CMD_HYDRAULIC = 8              # 液压压力，seed-relay 造的压差传感器 ch1=8
CMD_BUBBLE_COUNT = 0x09         # 光电计数，回 2 字节（docx 写 1 字节是笔误）
CMD_BUBBLE_RESET = (0x10, 0x0A) # 光电计数清零，回 1 字节。新板 0x10、旧板 0x0A（docs/数采板通信协议.md），
                                # 走哪个看 sensor_list.ch2；测试库里是旧板 10=0x0A，只认 0x10 时清零全落空
PRESSURE_CMDS = (2, 5, 6, 7)    # 量程 1 / 2.5 / 6 / 16 MPa，读哪一路都给同一个压力
RELAY_MASK = 0x7F               # bit0~bit6 = DY1~DY6、DY8
CMD_PUMP_RUN = 0x3100           # 31 01 启动 / 31 00 停止
CMD_PUMP_FLOW = 0x3200          # 32 xx 设定流量
CMD_PUMP_STATUS = 0x33          # 回 4 字节
TWO_BYTE_HEADS = (0x12, 0x31, 0x32)
PUMP_SWITCH_DELAY = 0.2         # 启动 K6 吸合后 / 停止 PWM_EN 拉低后各等 200 ms
# TGU0352-5D2-X 打气一侧的压力(kPa)-平均流量(L/min)曲线，全速，读自说明书图 3-8（docs/气泵TGU0352.md）
PUMP_CURVE_KPA = (0, 5, 10, 15, 20, 25, 30, 35, 40, 45, 50, 55, 57.5)
PUMP_CURVE_LPM = (3.74, 3.35, 3.1, 2.8, 2.4, 2.0, 1.65, 1.4, 1.15, 0.95, 0.65, 0.25, 0)
ATM_KPA = 101.325

HERE = os.path.dirname(os.path.abspath(__file__))
DEFAULT_CONTROL = os.path.join(HERE, "control.json")
DEFAULT_STATUS = os.path.join(HERE, "status.json")


def write_json_atomic(path, obj):
    """先写临时文件再改名：读的那一方永远看到完整 JSON，不会读到写了一半的内容。

    改名在 Windows 上会跟正在读这个文件的进程撞锁，抛 PermissionError。写状态失败无关紧要，
    下一次就补上了 —— 但它要是冒出来就会把整个模拟器带走，压力数据从此恒为 0。
    """
    tmp = path + ".tmp"
    try:
        with open(tmp, "w", encoding="utf-8") as f:
            json.dump(obj, f, ensure_ascii=False, indent=2)
        os.replace(tmp, path)
    except OSError:
        pass


class BoardSim:
    def __init__(self, args):
        self.port_name = args.port
        self.control_path = args.control
        self.status_path = args.status
        self.control = {
            "mode": args.mode,
            "step": args.step,
            "interval_ms": args.interval_ms,
            "bubble_per_sec": args.bubble_per_sec,
            "adc": args.initial_adc,
            "move_adc": 0,
            "pop_adc": args.pop_adc,
            "reseat_adc": args.reseat_adc,
            "relay_offline": False,
            "relay_write_fail": False,
            "supply_bit": 0,
            "vent_bit": 1,
            "clamp_bit": 2,
            "return_bit": 3,
            "hyd_step": 3000,
            "leak": 0,
            "hyd_leak": 0,
            "pump_full_rpm": 6000,
            "pump_no_fg": False,
            "pump_tank_l": 0.5,
            "pump_leak": 0.02,
            "pump_p_cmd": 1,
            "pump_p_full_kpa": 100,
            "pump_q_cmd": 3,
            "pump_q_full_lpm": 5,
            "stop": False,
        }
        write_json_atomic(self.control_path, self.control)

        self.relay_bits = 0
        self.adc = args.initial_adc
        self.hyd_adc = 0
        self.bubble_count = 0
        self.bubble_carry = 0.0
        self.cmd_count = 0
        self.last_tick = time.monotonic()
        self.sp = None

        self.pump_power = False      # K6
        self.pump_en = False         # PWM_EN
        self.pump_flow = 100         # 上电默认 100 = 最低速
        self.pump_oor = False        # 参数越界
        self.pump_en_at = None       # 启动后 PWM_EN 拉高的时刻
        self.pump_off_at = None      # 停止后 K6 断电的时刻
        self.pump_kpa = 0.0
        self.pump_lpm = 0.0
        self.pump_tick = time.monotonic()

    # ---------- 控制/状态文件 ----------
    def reload_control(self):
        try:
            with open(self.control_path, "r", encoding="utf-8") as f:
                data = json.load(f)
            if isinstance(data, dict):
                self.control.update(data)
                # A new relay_reset_seq clears the relay bitmap and the hydraulic pressure once
                # (a killed app can leave a relay on, or the clamp pressure up for the next script)
                seq = self.control.get("relay_reset_seq")
                if seq is not None and seq != getattr(self, "_relay_reset_seq", None):
                    self.relay_bits = 0
                    self.hyd_adc = 0
                    self._relay_reset_seq = seq
        except (OSError, ValueError):
            # 测试程序正在写、或文件暂时不在，下一轮再读
            pass

    STATUS_MIN_INTERVAL = 0.2      # 每条命令都写一次状态没必要，还会跟读的一方抢文件

    def write_status(self, force=False):
        # 继电器位图一变就必须马上落盘，不能被限流吞掉：上位机关完阀往往就不再发命令了，
        # 这一次跳过就再没有下一次，状态文件会永远停在关阀前的样子。
        if self.relay_bits != getattr(self, "_last_status_bits", None):
            force = True
        now = time.monotonic()
        if not force and (now - getattr(self, "_last_status", 0.0)) < self.STATUS_MIN_INTERVAL:
            return
        self._last_status = now
        self._last_status_bits = self.relay_bits
        bits = "".join("1" if (self.relay_bits >> b) & 1 else "0" for b in range(6, -1, -1))
        write_json_atomic(self.status_path, {
            "port": self.port_name,
            "relay_bits": self.relay_bits,
            "relay_text": bits,          # DY8 DY6 DY5..DY1
            "adc": self.adc,
            "hyd_adc": self.hyd_adc,
            "move_adc": int(self.control.get("move_adc") or 0),
            "bubble_count": self.bubble_count,
            "pump_power": self.pump_power,
            "pump_en": self.pump_en,
            "pump_flow": self.pump_flow,
            "pump_rpm": self.pump_rpm(),
            "pump_kpa": round(self.pump_kpa, 2),
            "pump_lpm": round(self.pump_lpm, 3),
            "cmd_count": self.cmd_count,
            "mode": self.control.get("mode"),
            "at": time.strftime("%Y-%m-%d %H:%M:%S"),
        })

    # ---------- 压力 ----------
    def step_pressure(self):
        interval = max(int(self.control.get("interval_ms") or 100), 10) / 1000.0
        now = time.monotonic()
        elapsed = now - self.last_tick
        if elapsed < interval:
            return
        ticks = int(elapsed / interval)
        self.last_tick = now
        self.step_hydraulic(ticks)

        if self.control.get("mode") == "manual":
            self.adc = max(0, min(int(self.control.get("adc") or 0), ADC_FULL_SCALE))
            self.step_bubbles(interval, ticks)
            return

        step = int(self.control.get("step") or 900)
        if step <= 0:
            step = 900
        # Supply on rises, vent on falls, both off holds (the seal test holds its pressure)
        rising = self.bit_on("supply_bit", 0)
        if rising:
            self.adc += (step - int(self.control.get("leak") or 0)) * ticks
        elif self.bit_on("vent_bit", 1):
            self.adc -= step * ticks
        else:
            self.adc -= int(self.control.get("leak") or 0) * ticks
        self.adc = max(0, min(self.adc, ADC_FULL_SCALE))

        # 安全阀起跳：压力涨到 pop_adc 就骤降到 reseat_adc（回座压力），跟真阀门一样。
        # 没有这一段的话 pump 模式下压力只会一路涨到满量程，上位机的"峰值回落判停"永远不触发，
        # 自动校验那条路就卡在开着阀不关。pop_adc<=0 表示不模拟起跳。
        pop = int(self.control.get("pop_adc") or 0)
        reseat = int(self.control.get("reseat_adc") or 0)
        if rising and pop > 0 and self.adc >= pop:
            self.adc = max(0, min(reseat, ADC_FULL_SCALE))

        self.step_bubbles(interval, ticks)

    def bit_on(self, key, default):
        return (self.relay_bits >> int(self.control.get(key, default))) & 1 == 1

    def step_hydraulic(self, ticks):
        # 0 = hold, so a test can keep the clamp dialog up
        step = int(self.control.get("hyd_step", 3000))
        if self.bit_on("clamp_bit", 2):
            self.hyd_adc += (step - int(self.control.get("hyd_leak") or 0)) * ticks
        elif self.bit_on("return_bit", 3):
            self.hyd_adc -= step * ticks
        else:
            self.hyd_adc -= int(self.control.get("hyd_leak") or 0) * ticks
        self.hyd_adc = max(0, min(self.hyd_adc, ADC_FULL_SCALE))

    # ---------- 气泵 ----------
    def pump_speed(self):
        """转速比例 0~1：占空比 = min(流量, 99)%，流量越大越慢"""
        return (1 - min(self.pump_flow, 99) / 100.0) if self.pump_en else 0.0

    def pump_rpm(self):
        if self.control.get("pump_no_fg"):
            return 0
        return min(int(round(float(self.control.get("pump_full_rpm") or 0) * self.pump_speed())), 0xFFFF)

    @staticmethod
    def curve_lpm(kpa):
        if kpa <= 0:
            return PUMP_CURVE_LPM[0]
        if kpa >= PUMP_CURVE_KPA[-1]:
            return 0.0
        i = bisect.bisect_right(PUMP_CURVE_KPA, kpa)
        x0, x1 = PUMP_CURVE_KPA[i - 1], PUMP_CURVE_KPA[i]
        y0, y1 = PUMP_CURVE_LPM[i - 1], PUMP_CURVE_LPM[i]
        return y0 + (y1 - y0) * (kpa - x0) / (x1 - x0)

    def step_pump(self):
        now = time.monotonic()
        dt = min(now - self.pump_tick, 1.0)
        self.pump_tick = now
        if self.pump_en_at is not None and now >= self.pump_en_at:
            self.pump_en, self.pump_en_at = True, None
        if self.pump_off_at is not None and now >= self.pump_off_at:
            self.pump_power, self.pump_off_at = False, None
        # 转速变了极限压力基本不变、流量按比例变（说明书 3.1 注 4）
        self.pump_lpm = self.curve_lpm(self.pump_kpa) * self.pump_speed()
        tank = max(float(self.control.get("pump_tank_l") or 0.5), 0.01)
        leak = max(float(self.control.get("pump_leak") or 0), 0.0) * self.pump_kpa
        self.pump_kpa = max(0.0, self.pump_kpa + (self.pump_lpm - leak) / 60.0 * ATM_KPA / tank * dt)

    def pump_adc(self, value, full_key, default_full):
        full = float(self.control.get(full_key) or default_full)
        return max(0, min(int(value / full * ADC_FULL_SCALE), ADC_FULL_SCALE))

    def handle_pump(self, cmd):
        """气泵三条命令；不是气泵命令返回 None"""
        if cmd & 0xFF00 == CMD_PUMP_RUN:
            if cmd & 0xFF:
                accepted_en = self.pump_en
                if not self.pump_en and self.pump_en_at is None:
                    self.pump_power, self.pump_off_at = True, None
                    self.pump_en_at = time.monotonic() + PUMP_SWITCH_DELAY
                return bytes((0x31, 0x01 if accepted_en else 0x00))
            self.pump_en, self.pump_en_at = False, None
            if self.pump_power:
                self.pump_off_at = time.monotonic() + PUMP_SWITCH_DELAY
            return bytes((0x31, 0x00))
        if cmd & 0xFF00 == CMD_PUMP_FLOW:
            v = cmd & 0xFF
            self.pump_oor = v > 100
            self.pump_flow = min(v, 100)
            return bytes((0x32, self.pump_flow))
        if cmd == CMD_PUMP_STATUS:
            rpm = self.pump_rpm()
            stat = (1 if self.pump_en else 0) | (2 if self.pump_oor else 0) | (4 if rpm > 0 else 0)
            return bytes((0x33, stat, (rpm >> 8) & 0xFF, rpm & 0xFF))
        if cmd == int(self.control.get("pump_p_cmd") or 0):
            v = self.pump_adc(self.pump_kpa, "pump_p_full_kpa", 100)
            return bytes(((v >> 8) & 0xFF, v & 0xFF))
        if cmd == int(self.control.get("pump_q_cmd") or 0):
            v = self.pump_adc(self.pump_lpm, "pump_q_full_lpm", 5)
            return bytes(((v >> 8) & 0xFF, v & 0xFF))
        return None

    def step_bubbles(self, interval, ticks):
        """气泡按"个/秒"折算到这几格。只要阀内有压力就冒 —— 手动模式是人工液压泵把压力
        顶住的，一样会冒泡，所以这里的判据是"有压力"，不是"继电器在给气"。"""
        per_sec = float(self.control.get("bubble_per_sec") or 0)
        if per_sec > 0 and self.adc > 0:
            self.bubble_carry += per_sec * interval * ticks
            whole = int(self.bubble_carry)
            if whole:
                self.bubble_carry -= whole
                self.bubble_count += whole

    # ---------- 收发 ----------
    def read_command(self):
        """第一个字节没来就立刻返回，让主循环去重读控制文件、推进压力。
        0x00 不是命令，丢掉不应答。
        0x12 / 0x31 / 0x32 要把第二个字节等齐 —— 两字节分两次到达时按一次读会错位一格。
        0x11 后面紧跟着还有字节就整条丢掉不应答（现场板子：11 00 不回）。"""
        head = self.sp.read(1)
        if not head or head[0] == 0x00:
            return None
        buf = bytearray(head)
        if buf[0] == 0x11:
            time.sleep(0.02)
            if self.sp.in_waiting:
                self.sp.reset_input_buffer()
                return None
            return bytes(buf)
        if buf[0] not in TWO_BYTE_HEADS:
            return bytes(buf)
        deadline = time.monotonic() + 1.0
        while len(buf) < 2 and time.monotonic() < deadline:
            chunk = self.sp.read(1)
            if chunk:
                buf.extend(chunk)
        return bytes(buf) if len(buf) == 2 else None

    def handle(self, cmd):
        if cmd == CMD_RELAY_READ:
            # relay_offline=true 时用错误操作码应答读继电器：Sensor_relay.Probe 只校验高字节
            # 是不是 0x11，回 00 00 就是干净的"探测失败"=没探到控制板。
            # 不能改成"不回话"——那样上位机要等满读超时，还会让后面的收发错位一格。
            if self.control.get("relay_offline"):
                return bytes((0x00, 0x00))
            return bytes((0x11, self.relay_bits & RELAY_MASK))
        if CMD_RELAY_WRITE_LO <= cmd <= CMD_RELAY_WRITE_HI:
            # relay_write_fail=true: wrong opcode, bits unchanged -> the host sees a failed write
            if self.control.get("relay_write_fail"):
                return bytes((0x00, 0x00))
            self.relay_bits = cmd & RELAY_MASK
            # 协议要求原样回显，上位机 Sensor_relay.Set 靠这个回显判成功
            return bytes((0x12, self.relay_bits))
        pump = self.handle_pump(cmd)
        if pump is not None:
            return pump
        if cmd == CMD_MOVEMENT:
            # 位移计：manual 模式下就是控制文件里的 move_adc。上位机按 5mm 量程折算，
            # 读数随阀门抬起变大（0 = 没抬起）
            mv = max(0, min(int(self.control.get("move_adc", 0)), ADC_FULL_SCALE))
            return bytes(((mv >> 8) & 0xFF, mv & 0xFF))
        if cmd == CMD_HYDRAULIC:
            return bytes(((self.hyd_adc >> 8) & 0xFF, self.hyd_adc & 0xFF))
        if cmd == CMD_BUBBLE_COUNT:
            n = min(self.bubble_count, 0xFFFF)
            return bytes(((n >> 8) & 0xFF, n & 0xFF))
        if cmd in CMD_BUBBLE_RESET:
            self.bubble_count = 0
            self.bubble_carry = 0.0
            return b"\x00"
        if cmd in PRESSURE_CMDS:
            return bytes(((self.adc >> 8) & 0xFF, self.adc & 0xFF))
        # 认不出来的命令回两个 0：跟真板子"没这个通道"的表现一致。
        # 不答会让上位机等满 ReadTimeout，把"命令不认识"伪装成"板子掉线"。
        return b"\x00\x00"

    def run(self):
        try:
            self.sp = serial.Serial(self.port_name, 9600, timeout=0.2, write_timeout=2)
        except serial.SerialException as ex:
            print("FATAL open %s: %s" % (self.port_name, ex))
            print("port may be held by another simulator, or this machine has no virtual COM pair")
            return 1

        print("board simulator holding %s (9600 8N1), mode=%s step=%s interval=%sms"
              % (self.port_name, self.control["mode"], self.control["step"], self.control["interval_ms"]))
        print("control: %s" % self.control_path)
        print("status : %s" % self.status_path)
        sys.stdout.flush()
        self.write_status()

        try:
            while True:
                self.reload_control()
                if self.control.get("stop"):
                    print("control.stop=true, exiting")
                    break
                self.step_pressure()
                self.step_pump()

                try:
                    buf = self.read_command()
                except serial.SerialException as ex:
                    print("rx failed (%s), retrying" % ex)
                    sys.stdout.flush()
                    time.sleep(0.2)
                    continue
                if not buf:
                    continue
                cmd = (buf[0] << 8) | buf[1] if len(buf) == 2 else buf[0]
                self.cmd_count += 1
                # Re-read so a switch the test flipped while read() was waiting applies to this command
                self.reload_control()
                reply = self.handle(cmd)
                try:
                    self.sp.write(reply)
                except serial.SerialException as ex:
                    # 上位机切页面时会关掉自己那一端，这一次写就超时。只丢这一条应答，
                    # 不能让整个模拟器退出——它一退，后面所有测量用例读到的都是 0。
                    print("tx failed (%s), dropping this reply" % ex)
                    sys.stdout.flush()
                    continue
                print("rx %s (=%d) -> tx %s" % (buf.hex(" ").upper(), cmd, reply.hex(" ").upper()))
                sys.stdout.flush()
                self.write_status()
        except KeyboardInterrupt:
            print("interrupted")
        finally:
            try:
                if self.sp and self.sp.is_open:
                    self.sp.close()
            except Exception:
                pass
            print("board simulator released %s, answered %d commands" % (self.port_name, self.cmd_count))
        return 0


def main():
    ap = argparse.ArgumentParser(description="ZGKK data-acquisition board simulator")
    ap.add_argument("port", nargs="?", default="COM1", help="serial port to hold (default COM1)")
    ap.add_argument("--mode", choices=("pump", "manual"), default="pump")
    ap.add_argument("--step", type=int, default=900, help="ADC counts per tick in pump mode")
    ap.add_argument("--interval-ms", type=int, default=100, dest="interval_ms")
    ap.add_argument("--bubble-per-sec", type=float, default=0.0, dest="bubble_per_sec")
    ap.add_argument("--initial-adc", type=int, default=0, dest="initial_adc")
    ap.add_argument("--pop-adc", type=int, default=0, dest="pop_adc",
                    help="valve pops at this ADC in pump mode (0 = never)")
    ap.add_argument("--reseat-adc", type=int, default=0, dest="reseat_adc",
                    help="ADC the pressure falls back to after a pop")
    ap.add_argument("--control", default=DEFAULT_CONTROL)
    ap.add_argument("--status", default=DEFAULT_STATUS)
    return BoardSim(ap.parse_args()).run()


if __name__ == "__main__":
    sys.exit(main())
