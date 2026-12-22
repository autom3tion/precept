#!/usr/bin/env bash
#
# Packs Precept, then installs the packages into an external consumer project and runs its tests.
# This is the gate that answers "can somebody actually use these packages?".
#
#   eng/verify-packages.sh
#   eng/verify-packages.sh --version 1.2.3
#
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
project="$repo_root/eng/package-tests/Precept.PackageTests/Precept.PackageTests.csproj"
version=""

while [[ $# -gt 0 ]]; do
	case "$1" in
		--version) version="$2"; shift 2 ;;
		-h|--help) sed -n '2,8p' "${BASH_SOURCE[0]}"; exit 0 ;;
		*) echo "unknown argument: $1" >&2; exit 1 ;;
	esac
done

pack_args=()
restore_args=()
if [[ -n "$version" ]]; then
	pack_args+=(--version "$version")
	restore_args+=("-p:PreceptPackageVersion=$version")
fi

# The ${a[@]+"${a[@]}"} form is for bash 3.2, which macOS still ships: there, expanding an empty
# array under `set -u` is an error rather than an empty list.
"$repo_root/eng/pack.sh" ${pack_args[@]+"${pack_args[@]}"}

# A private packages folder makes every run a cold install. Sharing the global one lets NuGet serve
# an already-extracted package of the same version, which hides exactly the packaging regressions
# this script exists to catch.
export NUGET_PACKAGES="$repo_root/artifacts/package-cache"
rm -rf "$NUGET_PACKAGES"

# Reqnroll writes code-behind next to the feature files; a stale one would mask a generator that
# never ran.
find "$repo_root/eng/package-tests" -name '*.feature.cs' -delete
rm -rf "$repo_root/eng/package-tests/Precept.PackageTests/bin" \
       "$repo_root/eng/package-tests/Precept.PackageTests/obj"

echo
echo "==> Restoring the consumer project against artifacts/packages"
dotnet restore "$project" ${restore_args[@]+"${restore_args[@]}"}

echo
echo "==> Building the consumer project"
dotnet build "$project" --no-restore --configuration Release ${restore_args[@]+"${restore_args[@]}"}

# Guards against the quietest failure mode of all: the Reqnroll generator plugin not reaching the
# consumer, which leaves feature files uncompiled and their scenarios simply absent from the run.
echo
echo "==> Checking that feature files were compiled"
if ! find "$repo_root/eng/package-tests" -name '*.feature.cs' | grep -q .; then
	echo "FAILED: no code-behind was generated for the .feature files." >&2
	echo "The Precept.Reqnroll package is not flowing Reqnroll.Tools.MsBuild.Generation to consumers." >&2
	exit 1
fi

# Precept's settings-copy target once put CopyToOutputDirectory on every loose file in a consumer's
# project rather than on precept*.json alone. Reqnroll globs '**/*.feature' without excluding bin, so
# a feature file that lands there is generated a second time — into a class named after the output
# path — and every scenario is discovered twice.
echo
echo "==> Checking that nothing but the settings files was copied to the output directory"
strays="$(find "$repo_root/eng/package-tests/Precept.PackageTests/bin" -name '*.feature' -o -name '*.feature.cs')"
if [[ -n "$strays" ]]; then
	echo "FAILED: feature files reached the output directory:" >&2
	echo "$strays" >&2
	echo "Reqnroll will generate a second copy of every scenario in them." >&2
	exit 1
fi

# The settings file is written into a project that has none, and Precept.PackageTests deliberately
# has one — so this needs a project of its own. Generated rather than committed: there is nothing in
# it worth keeping, and it has to be pristine on every run for the scaffold to fire at all. It sits
# under eng/package-tests to inherit the isolation the folder provides.
scaffold_project="$repo_root/eng/package-tests/Precept.ScaffoldCheck"
rm -rf "$scaffold_project"
mkdir -p "$scaffold_project"
cat > "$scaffold_project/Precept.ScaffoldCheck.csproj" <<PROJECT
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Precept.TestPlatform" Version="${version:-*-*}" />
  </ItemGroup>
</Project>
PROJECT

echo
echo "==> Checking that a project with no precept.json gets one"
dotnet build "$scaffold_project" --configuration Release

if [[ ! -f "$scaffold_project/precept.json" ]]; then
	echo "FAILED: building a project with no settings file did not create precept.json." >&2
	echo "PreceptCreateSettingsFile in the Precept.TestPlatform package's build targets did not run." >&2
	exit 1
fi

# Second half of the promise, and the easier half to break: the file has to reach the output
# directory on the build that created it, not on the one after.
if [[ ! -f "$scaffold_project/bin/Release/net10.0/precept.json" ]]; then
	echo "FAILED: the scaffolded precept.json was not copied beside the test binary." >&2
	echo "The build that creates the file has to add it to None itself; the SDK's glob ran before it existed." >&2
	exit 1
fi

rm -rf "$scaffold_project"

# The analyzer that reports an assertion nobody awaits travels in Precept.Core, which a test project
# never references itself. A consumer it does not reach sees nothing at all: the build succeeds and
# the test passes. So the project below references the runner alone and has the mistake in it.
analyzer_project="$repo_root/eng/package-tests/Precept.AnalyzerCheck"
rm -rf "$analyzer_project"
mkdir -p "$analyzer_project"
cat > "$analyzer_project/Precept.AnalyzerCheck.csproj" <<PROJECT
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Precept.TestPlatform" Version="${version:-*-*}" />
  </ItemGroup>
</Project>
PROJECT
cat > "$analyzer_project/Forgotten.cs" <<'SOURCE'
using Precept;
[TestSuite] public class Forgotten { [Test] public void Total() => Assert.That(1).ToBeEqualAsync(2); }
SOURCE
cat > "$analyzer_project/Awaited.cs" <<'SOURCE'
using Precept;
[TestSuite] public class Awaited { [Test] public async Task Total() => await Assert.That(1).ToBeEqualAsync(1); }
SOURCE

echo
echo "==> Checking that an assertion nobody awaits is reported"
analyzer_build="$(dotnet build "$analyzer_project" --configuration Release)" || {
	echo "$analyzer_build" >&2
	exit 1
}

if ! grep -q 'Forgotten.cs.*warning PRECEPT001' <<<"$analyzer_build"; then
	echo "$analyzer_build" >&2
	echo "FAILED: the analyzer in Precept.Core did not reach a project that references Precept.TestPlatform." >&2
	exit 1
fi

if grep -q 'Awaited.cs.*PRECEPT001' <<<"$analyzer_build"; then
	echo "$analyzer_build" >&2
	echo "FAILED: the analyzer reported an assertion that is awaited." >&2
	exit 1
fi

rm -rf "$analyzer_project"

# Pack excludes analyzers from a dependency unless told not to. The build above passes either way on
# the .NET 10 SDK, which ignores the exclusion, so what the packages say is checked on its own; see
# Directory.Build.targets.
for package in "$repo_root/artifacts/packages"/*.nupkg; do
	core_dependency="$(unzip -p "$package" '*.nuspec' | grep '<dependency id="Precept.Core"' || true)"
	if grep -qi 'exclude="[^"]*analyzers' <<<"$core_dependency"; then
		echo "FAILED: $(basename "$package") keeps the analyzer in Precept.Core from its consumers:" >&2
		echo "$core_dependency" >&2
		exit 1
	fi
done

echo
echo "==> Running the consumer's tests"
# Microsoft.Testing.Platform's `dotnet test` takes the project via --project, not positionally.
#
# --report-trx is asked for here rather than in a check of its own: the TRX writer is a dependency of
# Precept.TestPlatform, and the consumer above deliberately references nothing else, so a run that
# does not understand the option is a run in which that dependency stopped flowing. A TRX is what
# Azure DevOps' Tests tab and the VS Code extension read a run's outcomes out of, and the failure is
# an unrecognised option rather than a missing file — loud, but only if something asks.
trx_dir="$repo_root/artifacts/package-tests-results"
rm -rf "$trx_dir"

dotnet test --project "$project" --no-restore --configuration Release \
	${restore_args[@]+"${restore_args[@]}"} \
	-- --results-directory "$trx_dir" --report-trx --report-trx-filename package-tests.trx

if [[ ! -f "$trx_dir/package-tests.trx" ]]; then
	echo "FAILED: --report-trx wrote no TRX." >&2
	echo "Microsoft.Testing.Extensions.TrxReport is not reaching consumers of Precept.TestPlatform." >&2
	exit 1
fi

# The templates are the one package whose contents the build never compiles: `dotnet new` copies
# them, so a starter test that stopped compiling — an API renamed under it, a version left behind —
# would ship, and the first person to see it would be the one running `dotnet new`. Each template is
# scaffolded from the freshly packed Precept.Templates, built against the local feed, and its tests
# listed, which proves the starter test — and for the Reqnroll one, the feature file — reached
# discovery. A private template hive keeps this off the machine's own installed templates.
template_package="$(find "$repo_root/artifacts/packages" -name 'Precept.Templates.*.nupkg' | head -1)"
if [[ -z "$template_package" ]]; then
	echo "FAILED: eng/pack.sh produced no Precept.Templates package." >&2
	exit 1
fi

template_hive="$repo_root/artifacts/template-hive"
template_root="$repo_root/eng/package-tests/Precept.TemplateCheck"
rm -rf "$template_hive" "$template_root"
mkdir -p "$template_root"

echo
echo "==> Installing the templates into a private hive"
dotnet new install "$template_package" --debug:custom-hive "$template_hive"

check_template() {
	local short_name="$1" expected_test="$2"
	local project_dir="$template_root/$short_name"

	echo
	echo "==> Scaffolding $short_name and building it"
	dotnet new "$short_name" --name Checkout.Tests --output "$project_dir" --debug:custom-hive "$template_hive"

	# The template pins the Precept version it was stamped with, which is the version pack.sh
	# produces by default. A run with --version packs another, so the references are pointed at the
	# packages actually under test rather than at ones the local feed does not hold.
	if [[ -n "$version" ]]; then
		sed -i.bak -E "s/(Include=\"Precept\.[A-Za-z.]+\" Version=\")[^\"]+\"/\1$version\"/" "$project_dir"/*.csproj
		rm -f "$project_dir"/*.csproj.bak
	fi

	# Names that begin with a dot are what NuGet leaves out of a package by default.
	local agent_file
	for agent_file in AGENTS.md .mcp.json; do
		if [[ ! -f "$project_dir/$agent_file" ]]; then
			echo "FAILED: $short_name scaffolded no $agent_file." >&2
			exit 1
		fi
	done

	dotnet new "$short_name" --name Checkout.Tests --output "$project_dir-no-agents" --agents false \
		--debug:custom-hive "$template_hive"
	if [[ -f "$project_dir-no-agents/AGENTS.md" || -f "$project_dir-no-agents/.mcp.json" ]]; then
		echo "FAILED: $short_name --agents false scaffolded the agent files." >&2
		exit 1
	fi

	dotnet build "$project_dir" --configuration Release

	echo "==> Listing $short_name's tests"
	local listed
	listed="$(dotnet run --project "$project_dir" --configuration Release --no-build -- --list-tests)"
	if ! grep -qF "$expected_test" <<<"$listed"; then
		echo "FAILED: the $short_name starter test '$expected_test' was not discovered." >&2
		echo "$listed" >&2
		exit 1
	fi
}

check_template precept-web "An inline page can be opened and asserted"
check_template precept-web-reqnroll "Verify an inline page"

rm -rf "$template_root" "$template_hive"

# Precept.Mcp is a `dotnet tool`, not a library, so the consumer project above cannot exercise it:
# a tool package is never a PackageReference. It gets its own gate — installed from the same local
# feed and made to complete an MCP handshake, which is the cheapest thing that proves the entry
# point, the tool command name and the runtime dependencies all survived packing.
tool_path="$repo_root/artifacts/tool-install"
rm -rf "$tool_path"

# The exact version that was just packed, read off the package's own file name. Without one, tool
# install takes the highest version on any source, and once a release candidate is on nuget.org
# that is the published tool: this check then passes or fails on a package it did not build.
packed_mcp="$(ls "$repo_root/artifacts/packages"/Precept.Mcp.*.nupkg | head -n 1)"
tool_version="${version:-$(basename "$packed_mcp" .nupkg | sed 's/^Precept\.Mcp\.//')}"
tool_args=(--version "$tool_version")

echo
echo "==> Installing Precept.Mcp as a tool"
dotnet tool install Precept.Mcp \
	--tool-path "$tool_path" \
	--add-source "$repo_root/artifacts/packages" \
	${tool_args[@]+"${tool_args[@]}"}

echo
echo "==> Checking that the MCP server answers a handshake"
# The server exits as soon as stdin closes, so the sleep holds it open long enough to write the
# reply. Only stdout is captured: everything diagnostic goes to stderr precisely because stdout is
# the JSON-RPC channel, and a single stray line on it would corrupt the frame a client reads.
handshake="$( { printf '%s\n' \
	'{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"verify","version":"0"}}}' \
	'{"jsonrpc":"2.0","method":"notifications/initialized"}' \
	'{"jsonrpc":"2.0","id":2,"method":"tools/list"}'
	sleep 5; } | "$tool_path/precept-mcp" 2>/dev/null )"

if ! grep -q '"serverInfo"' <<<"$handshake"; then
	echo "FAILED: precept-mcp did not answer initialize." >&2
	echo "$handshake" >&2
	exit 1
fi

if ! grep -q 'precept_diagnose_project' <<<"$handshake"; then
	echo "FAILED: precept-mcp started but published no tools." >&2
	echo "$handshake" >&2
	exit 1
fi

# Every line on stdout has to be a JSON-RPC message. A build banner, a log line or a stray
# Console.WriteLine here is invisible in normal use and fatal to a client.
while IFS= read -r line; do
	[[ -z "$line" ]] && continue
	if [[ "$line" != '{"'* ]]; then
		echo "FAILED: precept-mcp wrote non-protocol output to stdout, which corrupts the transport:" >&2
		echo "  $line" >&2
		exit 1
	fi
done <<<"$handshake"

# Precept.Dashboard is the second tool. Starting it and asking it for its sessions is the cheapest
# proof that the ASP.NET Core runtime, the embedded page and the command name survived packing.
echo
echo "==> Installing Precept.Dashboard as a tool"
dotnet tool install Precept.Dashboard \
	--tool-path "$tool_path" \
	--add-source "$repo_root/artifacts/packages" \
	${tool_args[@]+"${tool_args[@]}"}

echo
echo "==> Checking that the dashboard starts and answers"
dashboard_file="$tool_path/dashboard.json"
PRECEPT_DASHBOARD_FILE="$dashboard_file" "$tool_path/precept-dashboard" --no-browser >/dev/null &
dashboard_pid=$!

for _ in $(seq 1 50); do
	[[ -f "$dashboard_file" ]] && break
	sleep 0.2
done

if [[ ! -f "$dashboard_file" ]]; then
	echo "FAILED: precept-dashboard did not announce itself in $dashboard_file." >&2
	kill "$dashboard_pid" 2>/dev/null || true
	exit 1
fi

dashboard_port="$(sed -E 's/.*"port":([0-9]+).*/\1/' "$dashboard_file")"
dashboard_key="$(sed -E 's/.*"key":"([^"]+)".*/\1/' "$dashboard_file")"

# The shell is public: it reads its key from its own address, so / must answer without one and
# carry the locked message for when it has none. Asserted positively - a failed or empty curl must
# not read as "locked".
if ! page="$(curl -fsS "http://127.0.0.1:$dashboard_port/")"; then
	echo "FAILED: precept-dashboard did not answer / ." >&2
	kill "$dashboard_pid" 2>/dev/null || true
	exit 1
fi

# Without the key the page socket and the api must refuse, proving the key check made it into the
# packed tool too; with it, as the page presents it, the api answers.
ui_without_key="$(curl -sS -o /dev/null -w '%{http_code}' \
	-H 'Connection: Upgrade' -H 'Upgrade: websocket' -H 'Sec-WebSocket-Version: 13' \
	-H 'Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==' -H "Origin: http://127.0.0.1:$dashboard_port" \
	"http://127.0.0.1:$dashboard_port/ui" || true)"
api_without_key="$(curl -sS -o /dev/null -w '%{http_code}' "http://127.0.0.1:$dashboard_port/api/sessions" || true)"
loader="$(curl -sS -o /dev/null -w '%{http_code}' "http://127.0.0.1:$dashboard_port/_framework/blazor.webassembly.js" || true)"
sessions="$(curl -fsS -H "X-Precept-Key: $dashboard_key" "http://127.0.0.1:$dashboard_port/api/sessions" || true)"
kill "$dashboard_pid" 2>/dev/null || true
wait "$dashboard_pid" 2>/dev/null || true

if ! grep -q "_framework/blazor.webassembly.js" <<<"$page" || [[ "$loader" != "200" ]]; then
	echo "FAILED: precept-dashboard did not serve its page (runtime loader: $loader); the embedded files are missing from the package." >&2
	exit 1
fi

if [[ "$ui_without_key" != "401" || "$api_without_key" != "401" ]]; then
	echo "FAILED: precept-dashboard let a request without the key in (/ui: $ui_without_key, /api/sessions: $api_without_key)." >&2
	exit 1
fi

# The run store is SQLite, whose native library the tool package has to carry for this machine. A
# dashboard without it still starts and says so on stderr, so the store itself is the check. Not empty,
# rather than there: the dashboard makes the file before SQLite is asked to open it.
if [[ ! -s "$tool_path/dashboard.db" ]]; then
	echo "FAILED: precept-dashboard did not open its run store; the package is missing SQLite's native library for this platform." >&2
	exit 1
fi

if [[ "$sessions" != "[]" ]]; then
	echo "FAILED: precept-dashboard did not answer /api/sessions with the key (got: $sessions)." >&2
	exit 1
fi

rm -rf "$tool_path"

echo
echo "==> Packages verified against an external consumer."
