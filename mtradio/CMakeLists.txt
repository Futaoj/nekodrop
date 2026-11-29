cmake_minimum_required(VERSION 3.20)
project(mtradio CXX)

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")
add_compile_definitions(_CRT_SECURE_NO_WARNINGS UNICODE _UNICODE)

include(../radio_common/compiler.cmake)
add_subdirectory(../radio_common radio_common)
add_library(mtcore STATIC src/mt7902.cpp src/mt7902_radio.cpp src/mt7902_sta.cpp)
target_include_directories(mtcore PUBLIC src)
target_link_libraries(mtcore PUBLIC radio_common cfgmgr32)

# The Wi-Fi station beside AWDL: the Intel radio's join, WPA2/WPA3 and TAP
# bridge (iwxradio/src, built with that project's warning level), driven
# through StaDevice by mt_station.cpp with host-side CCMP.
set(IWX_SRC ${CMAKE_CURRENT_SOURCE_DIR}/../iwxradio/src)
add_library(stashared STATIC ${IWX_SRC}/wifi_sta.cpp ${IWX_SRC}/tap.cpp ${IWX_SRC}/crypto.cpp ${IWX_SRC}/wpa3.cpp)
target_include_directories(stashared PUBLIC ${IWX_SRC})
target_compile_definitions(stashared PRIVATE WIN32_LEAN_AND_MEAN NOMINMAX)
target_link_libraries(stashared PUBLIC bcrypt setupapi)

add_library(mtsta STATIC src/mt_station.cpp src/ccmp.cpp)
target_link_libraries(mtsta PUBLIC mtcore stashared bcrypt)

# Shared with the legacy daemon --test-* entry point.
add_library(mtprobe_modes STATIC src/probe_radio.cpp src/radio_mt_runtime.cpp src/crash_marker.cpp)
target_link_libraries(mtprobe_modes PUBLIC mtcore shell32 ole32 advapi32)
add_executable(mtprobe src/probe_main.cpp)
target_link_libraries(mtprobe PRIVATE mtprobe_modes winmm)

add_executable(nekodrop-radio-mt src/radio_mt_main.cpp src/radio_mt_relay.cpp)
target_link_libraries(nekodrop-radio-mt PRIVATE mtsta mtprobe_modes winmm)

add_executable(ccmp_test tests/ccmp_test.cpp src/ccmp.cpp)
target_include_directories(ccmp_test PRIVATE src)
target_link_libraries(ccmp_test PRIVATE bcrypt)

enable_testing()
add_test(NAME ccmp COMMAND ccmp_test)
add_executable(connac_station_test tests/connac_station_test.cpp src/ccmp.cpp)
target_include_directories(connac_station_test PRIVATE src ${IWX_SRC})
target_link_libraries(connac_station_test PRIVATE bcrypt)
add_test(NAME connac_station COMMAND connac_station_test)
