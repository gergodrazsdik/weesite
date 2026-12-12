# check=skip=FromPlatformFlagConstDisallowed
# The Weesite web app. Build from the repo root: docker build -f Containerfile -t weesite .
# Base images are pinned by digest; Dependabot (docker, T-0028) proposes updates.
#
# x64 only (linux/amd64), what Container Apps runs: the build uses esbuild's linux-x64 binary and
# publishes ReadyToRun for linux-x64 with x64 native libraries (ONNX Runtime). Every stage names
# the platform, so on an arm64 host (an Apple silicon Mac) the build runs under emulation, which
# Docker Desktop and Podman machine provide, instead of failing with "exec format error" (F-0251).
# BuildKit's check against a constant --platform is skipped for that reason (the directive on the
# first line, where BuildKit reads it).

# The code highlighter (ADR 0012): the Rust library in native/highlight, built in a stage of its
# own so the SDK stage needs no Rust. It builds with this image's own Rust (RUST_VERSION, set by
# the image), not rust-toolchain.toml's stable, so rustup downloads nothing here; Dependabot moves
# the tag and digest.
# The platform is pinned on purpose (x64 only, above), so DL3029 is ignored.
# hadolint ignore=DL3029
FROM --platform=linux/amd64 docker.io/library/rust:1.100.0-slim-trixie@sha256:6014030547c3168bb80e700b7aaf653fbb92e5ac1e2712c49a1c9ec1beea49d8 AS highlighter
WORKDIR /src/native/highlight
COPY native/highlight/ ./
RUN RUSTUP_TOOLCHAIN="$RUST_VERSION" cargo build --release --locked --target-dir /out
# The third-party notices the library needs (F-0325): its syntaxes' licences, the licence texts of
# the crates it links (licenses/) and each added grammar's LICENSE, at their repository paths, so
# NOTICE's paths hold under /app/licenses in the image.
RUN mkdir -p /licenses/native/highlight \
    && cp --parents SYNTAX-LICENSES.md licenses/*/LICENSE grammars/*/LICENSE /licenses/native/highlight/

# Build: restore first (cached while only code changes), then publish.
# The platform is pinned on purpose (x64 only, above), so DL3029 is ignored.
# hadolint ignore=DL3029
FROM --platform=linux/amd64 mcr.microsoft.com/dotnet/sdk:11.0.100-resolute@sha256:df45bb838cf806ad4436aac1bf2246187824dd6b87c7c6d08b35238a33a57112 AS build
WORKDIR /src
COPY global.json nuget.config Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/Weesite.Content/Weesite.Content.csproj src/Weesite.Content/
COPY src/Weesite.Search/Weesite.Search.csproj src/Weesite.Search/
COPY src/Weesite.ServiceDefaults/Weesite.ServiceDefaults.csproj src/Weesite.ServiceDefaults/
COPY src/Weesite.Web/Weesite.Web.csproj src/Weesite.Web/
# ReadyToRun (F-0107): the app and its packages are compiled ahead of time for linux-x64, so a
# cold start on a quarter or half of a CPU doesn't wait for the JIT. The restore needs the same
# runtime and setting, to fetch the compiler.
RUN dotnet restore src/Weesite.Web/Weesite.Web.csproj --runtime linux-x64 -p:PublishReadyToRun=true
COPY src/Weesite.Content/ src/Weesite.Content/
COPY src/Weesite.Search/ src/Weesite.Search/
COPY src/Weesite.ServiceDefaults/ src/Weesite.ServiceDefaults/
COPY src/Weesite.Web/ src/Weesite.Web/
# Minify the scripts and stylesheets in place before publishing (T-0104), so the static assets it
# fingerprints and compresses are the minified ones; the repository keeps the readable sources.
# esbuild's linux-x64 npm package, pinned and checked by SHA-256 (npm's integrity hash matches).
ADD --checksum=sha256:9573bb2233aab0f9ea7647d5cca9726113cc1768de61d66b17267f4db84488f6 \
    https://registry.npmjs.org/@esbuild/linux-x64/-/linux-x64-0.28.2.tgz /tmp/esbuild.tgz
COPY scripts/minify.sh scripts/
RUN tar -xzf /tmp/esbuild.tgz -C /usr/local/bin --strip-components=2 package/bin/esbuild \
    && rm /tmp/esbuild.tgz \
    && scripts/minify.sh --in-place
COPY --from=highlighter /out/release/libweesite_highlight.so /native/
RUN dotnet publish src/Weesite.Web/Weesite.Web.csproj --no-restore --configuration Release --runtime linux-x64 --self-contained false -p:PublishReadyToRun=true -p:WeesiteHighlighterLibrary=/native/libweesite_highlight.so --output /app

# Run: chiseled Ubuntu (no shell, no package manager, non-root user); "extra" adds ICU and time
# zone data for localization.
# The platform is pinned on purpose (x64 only, above), so DL3029 is ignored.
# hadolint ignore=DL3029
FROM --platform=linux/amd64 mcr.microsoft.com/dotnet/aspnet:11.0.0-resolute-chiseled-extra@sha256:7155f29d8f7a7e45497d1b47ff8ea880919f1a8879d02368cd63bec71ef8d5f0
WORKDIR /app
COPY --from=build /app ./
# Weesite's licence and notices, and the highlighter's third-party notices (F-0325).
COPY LICENSE NOTICE ./licenses/
COPY --from=highlighter /licenses/ ./licenses/
# The embedding models (ADR 0003, ADR 0008): pinned to a Hugging Face commit and checked by SHA-256.
# scripts/fetch-model.sh reads these lines (checksum, URL, destination on three lines), so the
# tests use the same files. bge-small-en-v1.5 is the default; Search__EmbeddingModel picks
# multilingual-e5-small.
ADD --chmod=444 --checksum=sha256:6c9c6101a956d62dfb5e7190c538226c0c5bb9cb27b651234b6df063ee7dbfe4 \
    https://huggingface.co/Xenova/bge-small-en-v1.5/resolve/ea104dacec62c0de699686887e3f920caeb4f3e3/onnx/model_quantized.onnx \
    ./Models/bge-small-en-v1.5/model.onnx
ADD --chmod=444 --checksum=sha256:07eced375cec144d27c900241f3e339478dec958f92fddbc551f295c992038a3 \
    https://huggingface.co/Xenova/bge-small-en-v1.5/resolve/ea104dacec62c0de699686887e3f920caeb4f3e3/vocab.txt \
    ./Models/bge-small-en-v1.5/vocab.txt
ADD --chmod=444 --checksum=sha256:f80102d3f2a1229f387d3c81909990d8945513e347b0eab049f7de3c6f98c193 \
    https://huggingface.co/Xenova/multilingual-e5-small/resolve/761b726dd34fb83930e26aab4e9ac3899aa1fa78/onnx/model_quantized.onnx \
    ./Models/multilingual-e5-small/model.onnx
ADD --chmod=444 --checksum=sha256:cfc8146abe2a0488e9e2a0c56de7952f7c11ab059eca145a0a727afce0db2865 \
    https://huggingface.co/Xenova/multilingual-e5-small/resolve/761b726dd34fb83930e26aab4e9ac3899aa1fa78/sentencepiece.bpe.model \
    ./Models/multilingual-e5-small/sentencepiece.bpe.model
ENV ASPNETCORE_HTTP_PORTS=8080
# No ONNX Runtime telemetry to Microsoft (F-0261). The app turns it off itself too
# (src/Weesite.Search/OnnxTelemetry.cs); set here, it's in the environment from the start.
ENV ORT_DISABLE_TELEMETRY=1
# The image has no Fontconfig configuration; this one points at the app's own fonts (Open Graph
# cards, src/Weesite.Content/Fonts/README.md).
ENV FONTCONFIG_FILE=/app/Fonts/fonts.conf
EXPOSE 8080
# $APP_UID is the base image's numeric user ID (1654); hadolint 2.15+ can't see through the variable.
# hadolint ignore=DL3066
USER $APP_UID
ENTRYPOINT ["dotnet", "Weesite.Web.dll"]
