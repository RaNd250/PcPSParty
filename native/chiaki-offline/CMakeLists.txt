cmake_minimum_required(VERSION 3.24)
project(squaddock_chiaki_audio LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 23)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)

# Only the pinned upstream pure-audio translation units are compiled.
# No core session/PSN, network, peer-connection, input-device or credential code.
set(CHIAKI_CORE_PIN d15662dce2b301b822911422d3f6dec84da98232)
set(CHIAKI_CORE_SRC "" CACHE PATH "Clean checkout of pinned chiaki-ng-core")
if(NOT IS_DIRECTORY "${CHIAKI_CORE_SRC}/.git" AND NOT EXISTS "${CHIAKI_CORE_SRC}/.git")
  message(FATAL_ERROR "CHIAKI_CORE_SRC must be a Git checkout at the pinned revision")
endif()
find_package(Git REQUIRED)
execute_process(
  COMMAND "${GIT_EXECUTABLE}" -C "${CHIAKI_CORE_SRC}" rev-parse HEAD
  RESULT_VARIABLE pin_result OUTPUT_VARIABLE actual_pin OUTPUT_STRIP_TRAILING_WHITESPACE)
if(NOT pin_result EQUAL 0 OR NOT actual_pin STREQUAL CHIAKI_CORE_PIN)
  message(FATAL_ERROR "Unexpected upstream revision; use ${CHIAKI_CORE_PIN}")
endif()
execute_process(
  COMMAND "${GIT_EXECUTABLE}" -C "${CHIAKI_CORE_SRC}" status --porcelain --untracked-files=no
  RESULT_VARIABLE status_result OUTPUT_VARIABLE tracked_status OUTPUT_STRIP_TRAILING_WHITESPACE)
if(NOT status_result EQUAL 0 OR NOT tracked_status STREQUAL "")
  message(FATAL_ERROR "Upstream tracked source must be unmodified")
endif()
# Untracked files in the included source/header trees could shadow pinned files.
execute_process(
  COMMAND "${GIT_EXECUTABLE}" -C "${CHIAKI_CORE_SRC}" status --porcelain --untracked-files=all -- src include
  RESULT_VARIABLE source_status_result OUTPUT_VARIABLE source_status OUTPUT_STRIP_TRAILING_WHITESPACE)
if(NOT source_status_result EQUAL 0 OR NOT source_status STREQUAL "")
  message(FATAL_ERROR "Upstream source and header trees must contain only pinned files")
endif()

# Windows/offline CI uses an explicitly supplied static Opus prefix. No CMake
# dependency fetches, implicit package auto-install, or provider discovery.
if(WIN32)
  set(OPUS_ROOT "" CACHE PATH "Explicit vetted static Opus install prefix")
  if(NOT IS_DIRECTORY "${OPUS_ROOT}")
    message(FATAL_ERROR "Provide an explicit OPUS_ROOT (the verified static Opus build)")
  endif()
  set(SD_OPUS_INCLUDE "${OPUS_ROOT}/include/opus")
  set(SD_OPUS_LIBRARY "${OPUS_ROOT}/lib/opus.lib")
  set(OPUS_EXPECTED_SHA256 "" CACHE STRING "Expected static Opus library hash from trusted build")
  if(NOT EXISTS "${SD_OPUS_INCLUDE}/opus.h" OR NOT EXISTS "${SD_OPUS_LIBRARY}")
    message(FATAL_ERROR "Pinned static Opus output or header is missing")
  endif()
  file(SHA256 "${SD_OPUS_LIBRARY}" actual_opus_hash)
  string(TOLOWER "${OPUS_EXPECTED_SHA256}" expected_opus_hash)
  if(NOT actual_opus_hash STREQUAL expected_opus_hash)
    message(FATAL_ERROR "Opus SHA-256 mismatch; provide the digest from the trusted static build")
  endif()
  add_library(sd_opus STATIC IMPORTED)
  set_target_properties(sd_opus PROPERTIES
    IMPORTED_LOCATION "${SD_OPUS_LIBRARY}"
    INTERFACE_INCLUDE_DIRECTORIES "${SD_OPUS_INCLUDE}")
  set(opus_target sd_opus)
else()
  find_package(PkgConfig REQUIRED)
  pkg_check_modules(SD_OPUS REQUIRED IMPORTED_TARGET opus>=1.3.1)
  set(opus_target PkgConfig::SD_OPUS)
endif()

set(upstream_audio_files
  src/core/party/model/audio_level.cpp
  src/core/media/adapters/voice_encoder.cpp
  src/core/media/adapters/audio_decoder.cpp
  src/core/media/adapters/audio_output_layout.cpp)
set(audio_sources)
foreach(rel IN LISTS upstream_audio_files)
  if(NOT EXISTS "${CHIAKI_CORE_SRC}/${rel}")
    message(FATAL_ERROR "Pinned source file missing: ${rel}")
  endif()
  list(APPEND audio_sources "${CHIAKI_CORE_SRC}/${rel}")
endforeach()

add_library(squaddock_chiaki_audio SHARED voice_probe.cpp ${audio_sources})
target_include_directories(squaddock_chiaki_audio
  PUBLIC "${CMAKE_CURRENT_SOURCE_DIR}"
  PRIVATE "${CHIAKI_CORE_SRC}" "${CHIAKI_CORE_SRC}/include")
target_link_libraries(squaddock_chiaki_audio PRIVATE "${opus_target}")
target_compile_definitions(squaddock_chiaki_audio PRIVATE SQUADDOCK_AUDIO_BUILD)
set_target_properties(squaddock_chiaki_audio PROPERTIES
  CXX_VISIBILITY_PRESET hidden
  VISIBILITY_INLINES_HIDDEN YES)

# Test executable only uses the synthetic ABI. No test suite auto-discovery.
enable_testing()
add_executable(synthetic_voice_probe_test test_voice_probe.cpp)
target_link_libraries(synthetic_voice_probe_test PRIVATE squaddock_chiaki_audio)
add_test(NAME synthetic_voice_roundtrip COMMAND synthetic_voice_probe_test)
