# SPDX-License-Identifier: GPL-2.0-only
# The Intel radio daemon and its offline self-test. Builds with MSVC or
# clang-cl (scripts/build-radio.ps1 configures it).
cmake_minimum_required(VERSION 3.20)
project(iwxradio CXX)

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded")
include(../radio_common/compiler.cmake)
add_subdirectory(../radio_common radio_common)

set(IWX_DEFS UNICODE _UNICODE WIN32_LEAN_AND_MEAN NOMINMAX _CRT_SECURE_NO_WARNINGS)

add_executable(winawdl_radio
  src/radio_main.cpp src/radio_options.cpp src/radio_device.cpp
  src/iwx.cpp src/iwx_transport.cpp src/iwx_firmware.cpp src/iwx_mac.cpp src/iwx_ba.cpp src/iwx_txrx.cpp
  src/iwx_sta.cpp src/iwx_scan.cpp src/fw.cpp src/plat_win.cpp src/kdev.cpp
  src/crypto.cpp src/tap.cpp src/wifi_sta.cpp src/wpa3.cpp)
target_compile_definitions(winawdl_radio PRIVATE ${IWX_DEFS})
target_link_libraries(winawdl_radio PRIVATE radio_common bcrypt)

add_executable(iwx_selftest tests/selftest.cpp src/fw.cpp src/plat_win.cpp src/crypto.cpp src/wpa3.cpp)
target_link_libraries(iwx_selftest PRIVATE bcrypt)
target_compile_definitions(iwx_selftest PRIVATE ${IWX_DEFS})

enable_testing()
add_executable(radio_common_test ../radio_common/tests.cpp)
target_link_libraries(radio_common_test PRIVATE radio_common)
add_test(NAME radio_common COMMAND radio_common_test)

enable_testing()
add_executable(iwx_rx_storage_test tests/rx_storage_test.cpp)
add_test(NAME iwx_rx_storage COMMAND iwx_rx_storage_test)

add_executable(wifi_station_test tests/wifi_station_test.cpp src/wifi_sta.cpp src/wpa3.cpp src/crypto.cpp)
target_compile_definitions(wifi_station_test PRIVATE ${IWX_DEFS})
target_link_libraries(wifi_station_test PRIVATE bcrypt)
add_test(NAME wifi_station COMMAND wifi_station_test)
