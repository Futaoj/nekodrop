# SPDX-License-Identifier: GPL-2.0-only
# All Windows radio targets, including tests and shared libraries.
add_compile_options(/W4 /WX /utf-8 /GS /guard:cf "$<$<COMPILE_LANGUAGE:CXX>:/permissive-;/EHsc>")
add_link_options(/guard:cf)
