# Builds libMEWayland.so, the native Wayland presenter used on Hyprland (and other
# wlr-layer-shell compositors). `make install` copies it into the Unity project.
#
# Needs: a C compiler, pkg-config, wayland-scanner, wayland-protocols,
#        libwayland-client and libxkbcommon development files.

CC ?= cc
CFLAGS ?= -O2 -g
CFLAGS += -std=c11 -Wall -Wextra -fPIC -fvisibility=hidden
PKGS = wayland-client xkbcommon
WP_DIR := $(shell pkg-config --variable=pkgdatadir wayland-protocols)
SCANNER := $(shell pkg-config --variable=wayland_scanner wayland-scanner 2>/dev/null || echo wayland-scanner)

BUILD = build
INSTALL_DIR = ../../Assets/Plugins/x86_64

PROTOCOLS = \
	protocol/wlr-layer-shell-unstable-v1.xml \
	protocol/wlr-screencopy-unstable-v1.xml \
	$(WP_DIR)/unstable/xdg-output/xdg-output-unstable-v1.xml \
	$(WP_DIR)/stable/xdg-shell/xdg-shell.xml \
	$(WP_DIR)/stable/viewporter/viewporter.xml \
	$(WP_DIR)/staging/cursor-shape/cursor-shape-v1.xml \
	$(WP_DIR)/stable/tablet/tablet-v2.xml

PROTO_NAMES = $(basename $(notdir $(PROTOCOLS)))
PROTO_HEADERS = $(addprefix $(BUILD)/,$(addsuffix -client-protocol.h,$(PROTO_NAMES)))
PROTO_SOURCES = $(addprefix $(BUILD)/,$(addsuffix -protocol.c,$(PROTO_NAMES)))
PROTO_OBJECTS = $(PROTO_SOURCES:.c=.o)

vpath %.xml protocol $(WP_DIR)/unstable/xdg-output $(WP_DIR)/stable/xdg-shell $(WP_DIR)/stable/viewporter $(WP_DIR)/staging/cursor-shape $(WP_DIR)/stable/tablet

.PHONY: all install clean test
all: $(BUILD)/libMEWayland.so $(BUILD)/libMEPreload.so

$(BUILD):
	mkdir -p $(BUILD)

$(BUILD)/%-client-protocol.h: %.xml | $(BUILD)
	$(SCANNER) client-header $< $@

$(BUILD)/%-protocol.c: %.xml | $(BUILD)
	$(SCANNER) private-code $< $@

$(BUILD)/%-protocol.o: $(BUILD)/%-protocol.c
	$(CC) $(CFLAGS) $(shell pkg-config --cflags $(PKGS)) -c $< -o $@

$(BUILD)/mewayland.o: mewayland.c mewayland.h $(PROTO_HEADERS)
	$(CC) $(CFLAGS) $(shell pkg-config --cflags $(PKGS)) -I$(BUILD) -c $< -o $@

$(BUILD)/libMEWayland.so: $(BUILD)/mewayland.o $(PROTO_OBJECTS)
	$(CC) -shared -Wl,--no-undefined -Wl,-soname,libMEWayland.so -o $@ $^ $(shell pkg-config --libs $(PKGS))

# preloaded by launch.sh: hides monitor removals from Unity's Wayland backend (see mepreload.c)
$(BUILD)/libMEPreload.so: mepreload.c | $(BUILD)
	$(CC) $(CFLAGS) -shared -Wl,--no-undefined -Wl,-soname,libMEPreload.so -o $@ $< -ldl

# standalone test client: shows a dummy frame and prints input events
$(BUILD)/mewayland-test: test/mewayland-test.c mewayland.h $(BUILD)/libMEWayland.so
	$(CC) $(CFLAGS) -I. -o $@ $< -L$(BUILD) -lMEWayland -Wl,-rpath,'$$ORIGIN' -lm

test: $(BUILD)/mewayland-test

install: $(BUILD)/libMEWayland.so $(BUILD)/libMEPreload.so
	mkdir -p $(INSTALL_DIR)
	strip --strip-unneeded -o $(INSTALL_DIR)/libMEWayland.so $(BUILD)/libMEWayland.so
	strip --strip-unneeded -o $(INSTALL_DIR)/libMEPreload.so $(BUILD)/libMEPreload.so

clean:
	rm -rf $(BUILD)
