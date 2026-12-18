#!/bin/bash

# Build Diduny DEV and install to /Applications
# This script builds the development version with "Diduny DEV" name

set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
PROJECT_DIR="$(cd "$SCRIPT_DIR/.." && pwd)"
cd "$PROJECT_DIR"

PROJECT_NAME="Diduny"
SCHEME="Diduny DEV"
CONFIG="Debug"
# Set DEV_APP_NAME and DEV_BUNDLE_ID together to install a second DEV app.
APP_NAME="${DEV_APP_NAME:-Diduny DEV}"
BUNDLE_ID="${DEV_BUNDLE_ID:-ua.com.rmarinsky.diduny.dev}"
BUILD_DIR="$PROJECT_DIR/build/dev-install"
APP_PATH="$BUILD_DIR/Build/Products/${CONFIG}/${APP_NAME}.app"
INSTALL_PATH="/Applications/${APP_NAME}.app"
DESTINATION="platform=macOS,arch=$(uname -m)"
PBXPROJ_PATH="$PROJECT_DIR/${PROJECT_NAME}.xcodeproj/project.pbxproj"
# project.yml's MARKETING_VERSION is a placeholder; show the latest release tag instead.
MARKETING_VERSION="$(git describe --tags --abbrev=0 --match 'v*' 2>/dev/null || echo v0.0.0)"
MARKETING_VERSION="${MARKETING_VERSION#v}"

echo "=== Clean Install: $APP_NAME ==="
echo ""

# Step 1: Kill running process
echo "Killing $APP_NAME process if running..."
pkill -x "$APP_NAME" 2>/dev/null || true
sleep 1

# Step 2: Remove from /Applications
if [ -d "$INSTALL_PATH" ]; then
    echo "Removing existing installation from /Applications..."
    rm -rf "$INSTALL_PATH"
fi

# Note: Permissions are preserved to avoid re-granting during development
# To reset permissions manually, run:
#   tccutil reset Accessibility "$BUNDLE_ID"
#   tccutil reset ScreenCapture "$BUNDLE_ID"
#   tccutil reset Microphone "$BUNDLE_ID"

echo "Clean-up complete."
echo ""

echo "=== Building $APP_NAME ==="
echo ""

# Check if xcodegen is installed and project needs regenerating
if [ ! -f "$PBXPROJ_PATH" ] || [ "$PROJECT_DIR/project.yml" -nt "$PBXPROJ_PATH" ]; then
    echo "Generating Xcode project..."
    if ! command -v xcodegen &> /dev/null; then
        if command -v brew &> /dev/null; then
            echo "XcodeGen not found. Installing via Homebrew..."
            brew install xcodegen
        else
            echo "XcodeGen not found and Homebrew is not installed. Install xcodegen and re-run."
            exit 1
        fi
    fi

    if [ ! -f "$PROJECT_DIR/project.yml" ]; then
        echo "No project spec found at $PROJECT_DIR/project.yml"
        exit 1
    fi

    xcodegen generate --spec "$PROJECT_DIR/project.yml"
    echo ""
fi

# Clean previous build
echo "Cleaning previous build..."
rm -rf "$BUILD_DIR"

# Ensure build dir exists (needed for tee log file)
mkdir -p "$BUILD_DIR"

# DEV_ADHOC_SIGN=1: sign ad hoc as CI does (a Mac without the team's development certificate, e.g. the
# performance runs in docs/specs/perf). Permissions granted to a team-signed build do not carry over.
SIGN_ARGS=()
if [ "${DEV_ADHOC_SIGN:-0}" = 1 ]; then
    SIGN_ARGS=(CODE_SIGN_IDENTITY=- CODE_SIGN_STYLE=Manual DEVELOPMENT_TEAM= SKIP_REMOTE_MEDIA_RUNTIME=YES)
fi

# Build the app
echo "Building $APP_NAME ($CONFIG, version $MARKETING_VERSION)..."
if ! xcodebuild \
    -project "$PROJECT_DIR/${PROJECT_NAME}.xcodeproj" \
    -scheme "$SCHEME" \
    -configuration "$CONFIG" \
    -destination "$DESTINATION" \
    -derivedDataPath "$BUILD_DIR" \
    MARKETING_VERSION="$MARKETING_VERSION" \
    DEV_APP_NAME="$APP_NAME" \
    DEV_BUNDLE_ID="$BUNDLE_ID" \
    ${SIGN_ARGS[@]+"${SIGN_ARGS[@]}"} \
    clean build \
    | tee "$BUILD_DIR/xcodebuild.log"; then
    echo ""
    echo "Build failed. See log: $BUILD_DIR/xcodebuild.log"
    exit 1
fi

# Check if build succeeded
if [ ! -d "$APP_PATH" ]; then
    echo ""
    echo "Build failed. App not found at: $APP_PATH"
    echo "See log: $BUILD_DIR/xcodebuild.log"
    exit 1
fi

echo ""
echo "Build successful: $APP_PATH"

# Copy to /Applications
echo "Installing to $INSTALL_PATH..."
ditto "$APP_PATH" "$INSTALL_PATH"

# Clear quarantine attribute (keep Xcode's developer signature intact for TCC permissions)
xattr -cr "$INSTALL_PATH"

echo ""
echo "=== Installation Complete ==="
echo "App installed to: $INSTALL_PATH"
echo ""
# DEV_NO_LAUNCH=1: install only (scripts/perf/measure.sh launches the app itself).
if [ "${DEV_NO_LAUNCH:-0}" != 1 ]; then
    echo "Launching $APP_NAME..."
    open "$INSTALL_PATH"
fi
