# 脚本控制模式的纯逻辑自测：不开串口。把 ScriptBoard.cs / MiniJson.cs 和 SelfTest.cs 一起编成控制台程序跑，
# 核对串口应答表、pump 升压 / 起跳 / 回座、气泡、液压、继电器、故障开关、状态文件。改 ScriptBoard 或 board_sim.py 后跑一遍。
# 用法：powershell -File SelfTest\run.ps1      全过退出码 0
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
# 编出来的程序和测试时写的控制 / 状态文件都放工作区 TMP\zgkk_sp_simulator\selftest，每次先清空
$work = Join-Path $root "..\TMP\zgkk_sp_simulator\selftest"
if (Test-Path $work) { Remove-Item $work -Recurse -Force }
New-Item -ItemType Directory -Force -Path $work | Out-Null
$out = Join-Path $work "selftest.exe"
& $csc -nologo -out:$out (Join-Path $PSScriptRoot "SelfTest.cs") (Join-Path $root "ScriptBoard.cs") (Join-Path $root "MiniJson.cs") (Join-Path $root "PumpUnit.cs") (Join-Path $root "CmdAudit.cs") (Join-Path $root "FlowCheck.cs") (Join-Path $root "StationSync.cs") (Join-Path $root "BenchModel.cs") (Join-Path $root "BenchConfig.cs") -r:System.Runtime.Serialization.dll
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
& $out $work
exit $LASTEXITCODE
