$ErrorActionPreference = "Stop"

$source = Join-Path $PSScriptRoot "geometry-wasm\geometry.cpp"
$clipper = Join-Path $PSScriptRoot "geometry-wasm\vendor\Clipper2"
$include = Join-Path $clipper "include"
$outputDirectory = Join-Path $PSScriptRoot "wasm"
$output = Join-Path $outputDirectory "board_geometry.wasm"
$temporaryOutput = Join-Path $outputDirectory "board_geometry.build.wasm"
$objectDirectory = Join-Path ([IO.Path]::GetTempPath()) "board-editor-wasm-build"

$empp = Get-Command em++ -ErrorAction SilentlyContinue
if (-not $empp) { throw "em++ was not found. Run emsdk_env.ps1 in this PowerShell first." }
$emscriptenRoot = Split-Path $empp.Source
$upstreamRoot = Split-Path $emscriptenRoot
$clang = Join-Path $upstreamRoot "bin\clang++.exe"
$wasmLd = Join-Path $upstreamRoot "bin\wasm-ld.exe"
$systemLibrary = Join-Path $emscriptenRoot "cache\sysroot\lib\wasm32-emscripten"
if (-not (Test-Path $clang) -or -not (Test-Path $wasmLd)) {
  throw "The active emsdk does not contain clang++ and wasm-ld."
}

New-Item -ItemType Directory -Force $outputDirectory,$objectDirectory | Out-Null
$sources = @(
  @($source, (Join-Path $objectDirectory "geometry.o")),
  @((Join-Path $clipper "src\clipper.engine.cpp"), (Join-Path $objectDirectory "clipper.engine.o")),
  @((Join-Path $clipper "src\clipper.offset.cpp"), (Join-Path $objectDirectory "clipper.offset.o")),
  @((Join-Path $clipper "src\clipper.rectclip.cpp"), (Join-Path $objectDirectory "clipper.rectclip.o")),
  @((Join-Path $clipper "src\clipper.triangulation.cpp"), (Join-Path $objectDirectory "clipper.triangulation.o"))
)
foreach ($pair in $sources) {
  & $clang -target wasm32-unknown-emscripten -fignore-exceptions `
    -mllvm -combiner-global-alias-analysis=false -mllvm -enable-emscripten-sjlj `
    -mllvm -disable-lsr "--sysroot=$(Join-Path $emscriptenRoot 'cache\sysroot')" `
    -Xclang '-iwithsysroot/include\fakesdl' -Xclang '-iwithsysroot/include\compat' `
    "-I$include" -include iterator -O3 -std=c++20 -c $pair[0] -o $pair[1]
  if ($LASTEXITCODE -ne 0) { throw "C++ compilation failed with exit code $LASTEXITCODE" }
}

$exportNames = @(
  "alloc_f64", "free_f64", "voronoi_begin", "voronoi_begin_range", "voronoi_run_batch",
  "voronoi_total", "result_pointer", "result_length", "voronoi_finish", "polygon_boolean",
  "river_connection_candidates", "river_constraint_faces", "river_constraint_faces_snapped",
  "fragment_filter_begin", "fragment_filter_run_batch", "fragment_filter_total",
  "fragment_filter_finish", "clip_cells", "triangulate_areas", "hex_resample_begin",
  "hex_resample_run_batch", "hex_resample_total", "hex_resample_sampled", "hex_resample_finish",
  "hex_partition_domains", "hex_resample_set_domain_policy", "hex_partition_graph", "hex_resample_set_shape_options"
)
$exportArguments = $exportNames | ForEach-Object { "--export=$_" }
$objects = $sources | ForEach-Object { $_[1] }
& $wasmLd -o $temporaryOutput -Bstatic --strip-debug --allow-undefined `
  --export=setThrew --export=_initialize --export-memory @exportArguments --export-table `
  -z stack-size=65536 --max-memory=2147483648 --initial-heap=16777216 `
  --entry=_initialize --no-stack-first --table-base=1 --global-base=1024 @objects `
  "-L$systemLibrary" "-L$(Join-Path $emscriptenRoot 'src\lib')" `
  (Join-Path $systemLibrary "crt1_reactor.o") `
  -lGL-getprocaddr -lal -lhtml5 -lstandalonewasm-nocatch-memgrow -lstubs -lnoexit `
  -lc -ldlmalloc -lemcc '-lclang_rt.builtins' -lc++-noexcept -lc++abi-noexcept -lsockets `
  -mllvm -combiner-global-alias-analysis=false -mllvm -enable-emscripten-sjlj -mllvm -disable-lsr
if ($LASTEXITCODE -ne 0) { throw "WASM link failed with exit code $LASTEXITCODE" }

Move-Item -LiteralPath $temporaryOutput -Destination $output -Force
Write-Host "Built $output"
