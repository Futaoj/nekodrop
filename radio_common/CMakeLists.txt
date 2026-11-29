# SPDX-License-Identifier: GPL-2.0-only
add_library(radio_common STATIC ../iwxradio/src/proxy.cpp ../iwxradio/src/dma.cpp)
target_include_directories(radio_common PUBLIC ${CMAKE_CURRENT_SOURCE_DIR} ${CMAKE_CURRENT_SOURCE_DIR}/../iwxradio/src)
target_compile_options(radio_common PRIVATE /W4 /WX /permissive- /utf-8 /GS /guard:cf)
target_link_libraries(radio_common PUBLIC setupapi advapi32 winmm)
