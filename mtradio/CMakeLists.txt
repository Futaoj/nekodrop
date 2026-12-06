cmake_minimum_required(VERSION 3.20)
project(mtradio CXX)

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")
add_compile_definitions(_CRT_SECURE_NO_WARNINGS UNICODE _UNICODE)

add_library(mtcore STATIC src/mt7902.cpp src/mt7902_radio.cpp src/mt7902_sta.cpp src/mt7925_radio.cpp src/proxy.cpp src/dma.cpp)
target_include_directories(mtcore PUBLIC src)
target_compile_options(mtcore PRIVATE /W4 /permissive- /utf-8)
target_link_libraries(mtcore PUBLIC setupapi cfgmgr32)

# The Wi-Fi station beside AWDL: the Intel radio's join, WPA2/WPA3 and TAP
# bridge (iwxradio/src, built with that project's warning level), driven
# through StaDevice by mt_station.cpp with host-side CCMP.
set(IWX_SRC ${CMAKE_CURRENT_SOURCE_DIR}/../iwxradio/src)
add_library(stashared STATIC ${IWX_SRC}/wifi_sta.cpp ${IWX_SRC}/tap.cpp ${IWX_SRC}/crypto.cpp ${IWX_SRC}/wpa3.cpp)
target_include_directories(stashared PUBLIC ${IWX_SRC})
target_compile_definitions(stashared PRIVATE WIN32_LEAN_AND_MEAN NOMINMAX)
target_compile_options(stashared PRIVATE /W3 /EHsc /wd4005 /utf-8)
target_link_libraries(stashared PUBLIC bcrypt setupapi)

add_library(mtsta STATIC src/mt_station.cpp src/ccmp.cpp)
target_compile_options(mtsta PRIVATE /W4 /permissive- /utf-8)
target_link_libraries(mtsta PUBLIC mtcore stashared bcrypt)

add_executable(mtprobe src/probe_main.cpp)
target_compile_options(mtprobe PRIVATE /W4 /permissive- /utf-8)
target_link_libraries(mtprobe PRIVATE mtcore winmm)

add_executable(mtprobe7925 src/probe_main.cpp)
target_compile_definitions(mtprobe7925 PRIVATE MT7925_PROBE)
target_compile_options(mtprobe7925 PRIVATE /W4 /permissive- /utf-8)
target_link_libraries(mtprobe7925 PRIVATE mtcore winmm)

add_executable(mtprobe7927 src/probe_main.cpp)
target_compile_definitions(mtprobe7927 PRIVATE MT7927_PROBE)
target_compile_options(mtprobe7927 PRIVATE /W4 /permissive- /utf-8)
target_link_libraries(mtprobe7927 PRIVATE mtcore winmm)

add_executable(nekodrop-radio-mt src/radio_mt_main.cpp)
target_include_directories(nekodrop-radio-mt PRIVATE ${CMAKE_CURRENT_SOURCE_DIR}/../mtkradio/src)
target_compile_options(nekodrop-radio-mt PRIVATE /W4 /permissive- /utf-8)
target_link_libraries(nekodrop-radio-mt PRIVATE mtsta winmm advapi32)

add_executable(test-mt7925-nic-reply tests/test_mt7925_nic_reply.cpp)
target_include_directories(test-mt7925-nic-reply PRIVATE src)
target_compile_options(test-mt7925-nic-reply PRIVATE /W4 /permissive- /utf-8 /UNDEBUG)
enable_testing()
add_test(NAME mt7925-nic-reply COMMAND test-mt7925-nic-reply)

add_executable(test-mt7925-rx tests/test_mt7925_rx.cpp)
target_compile_options(test-mt7925-rx PRIVATE /W4 /permissive- /utf-8 /UNDEBUG)
target_link_libraries(test-mt7925-rx PRIVATE mtcore)
add_test(NAME mt7925-rx COMMAND test-mt7925-rx)

add_executable(ccmp_test tests/ccmp_test.cpp src/ccmp.cpp)
target_include_directories(ccmp_test PRIVATE src)
target_compile_options(ccmp_test PRIVATE /W4 /permissive- /utf-8)
target_link_libraries(ccmp_test PRIVATE bcrypt)

add_executable(test-awdl-policy tests/test_awdl_policy.cpp)
target_include_directories(test-awdl-policy PRIVATE src)
target_compile_options(test-awdl-policy PRIVATE /W4 /permissive- /utf-8)
