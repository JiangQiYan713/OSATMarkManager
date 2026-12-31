#!/usr/bin/env bash
# 生成 Windows x64 单文件程序，目标电脑无需安装运行库。
set -euo pipefail
cd "$(dirname "$0")"
for p in App LaserSim; do
  dotnet publish "src/OsatMark.$p" -c Release -r win-x64 --self-contained -o publish \
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true \
    -p:DebugType=none -p:SatelliteResourceLanguages=zh-Hans
done
ls -l publish
