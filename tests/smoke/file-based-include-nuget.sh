#!/usr/bin/env bash
# Linux / Bash, .NET SDK 10.0.404 以降の 10.0.4xx。ビルド時のみ nuget.org を使用。
# 実行: bash tests/smoke/file-based-include-nuget.sh
set -euo pipefail
repo=$(cd "$(dirname "$0")/../.." && pwd)
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
export HOME="$work/home" DOTNET_CLI_HOME="$work/home" XDG_DATA_HOME="$work/data"
export XDG_RUNTIME_DIR="$work/runtime" XDG_CONFIG_HOME="$work/config" TMPDIR="$work/tmp"
export NUGET_PACKAGES="$work/packages" NUGET_HTTP_CACHE_PATH="$work/http"
mkdir -p "$HOME/.nuget/NuGet" "$XDG_DATA_HOME" "$XDG_CONFIG_HOME" "$TMPDIR" "$work"/{build,feed,package,flow}
mkdir -m 700 "$XDG_RUNTIME_DIR"
# CI に他の SDK が同居していても、検証環境の親ディレクトリで対象 SDK を選択する。
# ユーザー向けフローのディレクトリには global.json を追加しない。
printf '{"sdk":{"version":"10.0.404","rollForward":"latestPatch","allowPrerelease":false}}\n' > "$work/global.json"
version=0.0.0-local.smoke
opts=(-p:TargetFrameworks=net10.0 "-p:PackageVersion=$version" -p:UseSharedCompilation=false -m:1 --disable-build-servers)

# 作業ツリーや配布済みパッケージではなく、今のソースから作った CLI をテストする。
(cd "$repo" && tar --exclude=bin --exclude=obj -cf - src README.md Directory.Build.props) | tar -C "$work/build" -xf -
cd "$work/build"
for project in Engine Cli; do
    dotnet pack "src/Devo6.WorkFlow.$project/Devo6.WorkFlow.$project.csproj" -c Release -o "$work/feed" "${opts[@]}"
done
# 復元済みの推移依存も検証用フィードに揃える。実行時に使うのはこのフィードだけ。
find "$NUGET_PACKAGES" -type f -name '*.nupkg' -exec ln -s '{}' "$work/feed/" \;
cat > "$work/package/Child.Only.csproj" <<'PROJECT'
<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>
  <TargetFramework>net10.0</TargetFramework><Version>1.0.0</Version>
</PropertyGroup></Project>
PROJECT
echo 'namespace Child.Only; public static class Marker { public static string Get() => "child-package-ok"; }' > "$work/package/Marker.cs"
dotnet pack "$work/package/Child.Only.csproj" -c Release -o "$work/feed" -m:1 --disable-build-servers

printf '<configuration><packageSources><clear/><add key="smoke" value="%s"/></packageSources></configuration>\n' "$work/feed" > "$HOME/.nuget/NuGet/NuGet.Config"
dotnet tool install Devo6.WorkFlow.Cli --version "$version" --tool-path "$work/tools" --configfile "$HOME/.nuget/NuGet/NuGet.Config"
cd "$work/flow"
sdk_version=$(dotnet --version)
echo "Smoke SDK: $sdk_version"
for f in Parent.cs Child.cs; do
    printf '#:property OutputType=Library\n#:property TargetFramework=net10.0\n#:property PublishAot=false\n#:package Devo6.WorkFlow.Engine@[%s]\n' "$version" > "$f"
done
cat >> Parent.cs <<'CS'
#:include Child.cs
using Devo6.WorkFlow.Engine;
using Devo6.WorkFlow.Abstractions;
[WorkflowEntry("Main")]
public sealed class Parent : IWorkflowEntryProvider
{
    public IWorkflowEntry Create() => CompositeStep.Define("Main")
        .RunAsync("Child", ChildFlow.Define().ExecuteAsync);
}
CS
cat >> Child.cs <<'CS'
#:package Child.Only@[1.0.0]
using Devo6.WorkFlow.Engine;
using Devo6.WorkFlow.Abstractions;
[WorkflowEntry("Child")]
public sealed class ChildFlow : IWorkflowEntryProvider
{
    public IWorkflowEntry Create() => Define();
    internal static CompositeStep<string> Define() => CompositeStep.Define("Child")
        .Run("Marker", _ => { var value = Child.Only.Marker.Get(); System.Console.WriteLine(value); return value; });
}
CS
run="$work/tools/engine"
for entry in Main Child; do
    file=Parent.cs; [[ $entry == Child ]] && file=Child.cs
    "$run" validate "$file" --entry "$entry" > "$work/$entry.validate" 2>&1 || { cat "$work/$entry.validate"; exit 1; }
    grep -Fx "Validation succeeded." "$work/$entry.validate"
    if grep -Fq 'child-package-ok' "$work/$entry.validate"; then
        echo 'validate がステップを実行しました' >&2; exit 1
    fi
    "$run" run "$file" --entry "$entry" > "$work/$entry.log" 2>&1 || { cat "$work/$entry.log"; exit 1; }
    grep -Fx 'child-package-ok' "$work/$entry.log"
    grep -Fx "Succeeded: $entry" "$work/$entry.log"
done
expect_error() {
    local code=$1; shift
    if "$run" run Parent.cs "$@" > "$work/error.log" 2>&1; then
        echo "Expected $code but command succeeded" >&2; return 1
    fi
    grep -F "$code:" "$work/error.log"
}
expect_error SCRIPT_NUGET_LOCK_MISSING --locked
expect_error SCRIPT_REFERENCE_NOT_ALLOWED --allow-nuget "Devo6.WorkFlow.Engine,$version"
test -z "$(find . -mindepth 1 ! -name Parent.cs ! -name Child.cs -print)"
test -z "$(find "$TMPDIR" -maxdepth 1 -type d -name 'devo6-sdk-*' -print -quit)"
echo 'PASS: 親・子の直接実行、lock・許可リストの検査、フローのフォルダは .cs 2本のみ'
