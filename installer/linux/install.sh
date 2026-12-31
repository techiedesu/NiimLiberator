#!/bin/sh
# Installs or removes NiimLiberator on Linux.
# Run as your normal user account, not as root.
set -eu

PROGRAM_NAME="NiimLiberator.Tray"
INSTALL_DIR="${HOME}/.local/opt/niimliberator"
DATA_HOME="${XDG_DATA_HOME:-${HOME}/.local/share}"
CONFIG_HOME="${XDG_CONFIG_HOME:-${HOME}/.config}"
APPLICATIONS_DIR="${DATA_HOME}/applications"
ICONS_DIR="${DATA_HOME}/icons/hicolor/scalable/apps"
AUTOSTART_DIR="${CONFIG_HOME}/autostart"
UDEV_RULE="/etc/udev/rules.d/70-niimliberator.rules"

SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"

die() {
    echo "error: $*" >&2
    exit 1
}

if [ "$(id -u)" -eq 0 ]; then
    die "Do not run this script as root. Run it as your normal user account."
fi

# A running program holds the local port, which adding the printer needs.
stop_program() {
    pkill -u "$(id -u)" -f "^${INSTALL_DIR}/${PROGRAM_NAME}" || true
}

uninstall() {
    stop_program
    echo "Removing the system printer..."
    if ! "${INSTALL_DIR}/${PROGRAM_NAME}" --remove-printer; then
        echo "Could not remove the system printer. Is CUPS installed and running?"
    fi

    echo "Removing files..."
    rm -f "${INSTALL_DIR}/${PROGRAM_NAME}"
    rm -f "${APPLICATIONS_DIR}/niimliberator.desktop"
    rm -f "${AUTOSTART_DIR}/niimliberator.desktop"
    rm -f "${ICONS_DIR}/niimliberator.svg"

    if [ -f "${UDEV_RULE}" ]; then
        sudo rm -f "${UDEV_RULE}"
        sudo udevadm control --reload
        sudo udevadm trigger --subsystem-match=tty --action=change
    fi

    echo "Done. Settings in ${DATA_HOME}/NiimLiberator are kept."
}

install() {
    stop_program

    # Binary
    mkdir -p "${INSTALL_DIR}"
    cp "${SCRIPT_DIR}/${PROGRAM_NAME}" "${INSTALL_DIR}/${PROGRAM_NAME}.new"
    mv "${INSTALL_DIR}/${PROGRAM_NAME}.new" "${INSTALL_DIR}/${PROGRAM_NAME}"
    chmod +x "${INSTALL_DIR}/${PROGRAM_NAME}"
    echo "Installed binary to ${INSTALL_DIR}/${PROGRAM_NAME}"

    # Desktop file
    mkdir -p "${APPLICATIONS_DIR}"
    sed "s|@PROGRAM@|\"${INSTALL_DIR}/${PROGRAM_NAME}\"|" "${SCRIPT_DIR}/niimliberator.desktop" \
        > "${APPLICATIONS_DIR}/niimliberator.desktop"
    echo "Installed desktop file to ${APPLICATIONS_DIR}/niimliberator.desktop"

    # Icon
    mkdir -p "${ICONS_DIR}"
    cp "${SCRIPT_DIR}/logo.svg" "${ICONS_DIR}/niimliberator.svg"
    echo "Installed icon to ${ICONS_DIR}/niimliberator.svg"

    # udev rule
    if [ -f "${UDEV_RULE}" ] && diff -q "${SCRIPT_DIR}/70-niimliberator.rules" "${UDEV_RULE}" > /dev/null 2>&1; then
        echo "udev rule already up to date, skipping."
    else
        sudo install -m 644 "${SCRIPT_DIR}/70-niimliberator.rules" "${UDEV_RULE}"
        sudo udevadm control --reload
        sudo udevadm trigger --subsystem-match=tty --action=change
        echo "Installed udev rule to ${UDEV_RULE}"
    fi

    # System printer
    echo "Adding the system printer..."
    if ! "${INSTALL_DIR}/${PROGRAM_NAME}" --add-printer; then
        echo "Could not add the system printer. Is CUPS installed and running?"
        echo "Start CUPS with: sudo systemctl start cups"
        exit 1
    fi

    echo ""
    echo "Done. Connect the printer over USB and start NiimLiberator."
}

case "${1:-}" in
    --uninstall) uninstall ;;
    "")          install ;;
    *) die "Usage: install.sh [--uninstall]" ;;
esac
