#!/usr/bin/env python3
"""Freeze Average output by executing the original 7.0.5 C# sampler.

The capture sampler was never Python code. Its oracle is the actual prior C#
implementation, compiled from a frozen source copy, not a reimplementation. The
existing mapping and sender fixtures continue to come from the Python service.
Requires .NET SDK 6. No earlier Git history or network access is needed to read
the baseline source.
"""
import argparse
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[2]
BASELINE = "7.0.5"
SOURCE = Path(__file__).parent / "oracle" / BASELINE
SOURCE_HASHES = {
    "Sampler.cs": "36764bd210dd9959de102e59e0613cb011bf7db75a33cfd2684b274c357319ce",
    "Config.cs": "aaa435e895234f33d508f132103effe619a053e7103a74984b9ed0b0a4009aec",
}
TARGET = Path(__file__).parent / "fixtures/capture-average.json"
RUNNER = r'''
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json;
using HueSyncProbe;

class Program
{
    static void Main(string[] args)
    {
        var cases = new List<object>();
        byte[][] swatches = {
            new byte[] {16,128,128}, new byte[] {235,128,128}, new byte[] {126,128,128},
            new byte[] {81,90,240}, new byte[] {145,54,34}, new byte[] {41,240,110},
            new byte[] {170,166,16}, new byte[] {106,202,222}, new byte[] {210,16,146}
        };
        string[] names = { "black", "white", "grey", "red", "green", "blue", "cyan", "magenta", "yellow",
            "rainbow-stripes", "red-blue-mixed", "letterboxed", "noise" };
        for (int sample = 0; sample < names.Length; sample++)
        {
            int w = 64, h = 36, hc = 16, vc = 9;
            int top = sample == 11 ? 4 : 0, bottom = sample == 11 ? 32 : h;
            var y = new byte[w*h]; var uv = new byte[w*h/2];
            uint random = 1234567;
            byte Next() { random = unchecked(random * 1664525 + 1013904223); return (byte)(random >> 24); }
            for (int row = 0; row < h; row += 2)
                for (int col = 0; col < w; col += 2)
                {
                    byte[] pixel = sample < 9 ? swatches[sample]
                        : sample == 10 ? swatches[((col / 2 + row / 2) % 5) < 3 ? 3 : 5]
                        : swatches[3 + (col * 6 / w)];
                    if (row < top || row >= bottom) pixel = swatches[0];
                    if (sample == 12) pixel = new[] { (byte)(16 + Next() % 220), Next(), Next() };
                    y[row*w+col] = y[row*w+col+1] = y[(row+1)*w+col] = y[(row+1)*w+col+1] = pixel[0];
                    uv[row/2*w+col] = pixel[1]; uv[row/2*w+col+1] = pixel[2];
                }
            var packet = new byte[(hc+vc)*6];
            const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
            typeof(Sampler).GetMethod("ResetTemporalState", flags).Invoke(null, new object[] {(hc+vc)*2});
            typeof(Sampler).GetMethod("BuildFrame", flags).Invoke(null,
                new object[] {y,uv,w,h,top,bottom,hc,vc,packet});
            cases.Add(new { name=names[sample], w,h,hc,vc,top,bottom,y,uv,rgb=Convert.ToHexString(packet).ToLowerInvariant() });
        }
        var gamut = new List<object>();
        Type rgbType = typeof(Sampler).GetNestedType("LinearRgb", BindingFlags.NonPublic);
        foreach (double[] rgb in new[] {new[] {0.0,0,0}, new[] {1.0,0,0}, new[] {0.0,1,0}, new[] {0.0,0,1},
            new[] {1.0,1,1}, new[] {.3,.3,.3}, new[] {.9,.2,.6}, new[] {.03,.5,.1}})
        {
            object value = Activator.CreateInstance(rgbType, new object[] {rgb[0],rgb[1],rgb[2]});
            object mapped = typeof(Sampler).GetMethod("MapToHueGamutC", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, new[] {value});
            double[] result = { (double)rgbType.GetField("R").GetValue(mapped),
                (double)rgbType.GetField("G").GetValue(mapped), (double)rgbType.GetField("B").GetValue(mapped) };
            gamut.Add(new { input=rgb, output=result });
        }
        File.WriteAllText(args[0], JsonSerializer.Serialize(new {cases,gamut}));
    }
}
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", action="store_true")
    args = parser.parse_args()
    dotnet = shutil.which("dotnet") or str(Path.home() / ".dotnet/dotnet")
    with tempfile.TemporaryDirectory(prefix="huesync-capture-oracle-") as temporary:
        work = Path(temporary)
        for name, digest in SOURCE_HASHES.items():
            source = (SOURCE / name).read_bytes()
            if hashlib.sha256(source).hexdigest() != digest:
                raise SystemExit("Frozen capture oracle changed: " + name)
            (work / name).write_bytes(source)
        (work / "Oracle.csproj").write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>'
            '<OutputType>Exe</OutputType><TargetFramework>net6.0</TargetFramework>'
            '</PropertyGroup></Project>')
        (work / "Program.cs").write_text(RUNNER)
        subprocess.run([dotnet, "build", str(work / "Oracle.csproj"), "--nologo", "--verbosity", "quiet",
                        "-m:1", "-p:UseSharedCompilation=false"], check=True, cwd=ROOT)
        result = work / "result.json"
        subprocess.run([dotnet, str(work / "bin/Debug/net6.0/Oracle.dll"), str(result)], check=True)
        fixtures = {"baseline": BASELINE, "source_sha256": SOURCE_HASHES, **json.loads(result.read_text())}
        rendered = json.dumps(fixtures, indent=2) + "\n"
    if args.check:
        if TARGET.read_text() != rendered:
            raise SystemExit("Capture fixtures differ from the 7.0.5 sampler.")
        print("Capture fixtures match the original 7.0.5 sampler.")
    else:
        TARGET.write_text(rendered)
        print("Wrote " + str(TARGET.relative_to(ROOT)))


if __name__ == "__main__":
    main()
