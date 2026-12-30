cmake_minimum_required(VERSION 3.24)
project(squaddock_loopback_peer_qa LANGUAGES C CXX)
if(NOT CMAKE_SYSTEM_NAME STREQUAL "Linux" AND NOT WIN32)
  message(FATAL_ERROR "This test is gated to an isolated Linux loopback network namespace")
endif()
set(CMAKE_CXX_STANDARD 23)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)

set(CHIAKI_CORE_SRC "" CACHE PATH "Clean pinned chiaki-ng-core checkout")
set(LDC_SRC "" CACHE PATH "Clean pinned official libdatachannel checkout")
set(LDC_BUILD "" CACHE PATH "Verified isolated static libdatachannel build")
find_package(Git REQUIRED)
find_package(Python3 REQUIRED COMPONENTS Interpreter)
find_package(OpenSSL REQUIRED COMPONENTS SSL Crypto)
find_package(Threads REQUIRED)
if(WIN32)
  set(OPUS_ROOT "" CACHE PATH "Trusted pinned static Opus prefix")
  set(OPUS_EXPECTED_SHA256 "" CACHE STRING "Static Opus hash")
  if(NOT EXISTS "${OPUS_ROOT}/lib/opus.lib" OR NOT EXISTS "${OPUS_ROOT}/include/opus/opus.h")
    message(FATAL_ERROR "Pinned Opus build missing")
  endif()
  file(SHA256 "${OPUS_ROOT}/lib/opus.lib" actual)
  string(TOLOWER "${OPUS_EXPECTED_SHA256}" expected)
  if(NOT actual STREQUAL expected)
    message(FATAL_ERROR "Pinned Opus digest mismatch")
  endif()
  add_library(SD_OPUS STATIC IMPORTED)
  set_target_properties(SD_OPUS PROPERTIES IMPORTED_LOCATION "${OPUS_ROOT}/lib/opus.lib"
    INTERFACE_INCLUDE_DIRECTORIES "${OPUS_ROOT}/include/opus")
else()
  find_package(PkgConfig REQUIRED)
  pkg_check_modules(OPUS REQUIRED IMPORTED_TARGET opus>=1.3.1)
  add_library(SD_OPUS ALIAS PkgConfig::OPUS)
endif()

function(require_git_pin source pin)
  execute_process(COMMAND "${GIT_EXECUTABLE}" -C "${source}" rev-parse HEAD
    RESULT_VARIABLE error OUTPUT_VARIABLE actual OUTPUT_STRIP_TRAILING_WHITESPACE)
  if(NOT error EQUAL 0 OR NOT actual STREQUAL pin)
    message(FATAL_ERROR "Pinned source mismatch: ${source}")
  endif()
  execute_process(COMMAND "${GIT_EXECUTABLE}" -C "${source}" status --porcelain --untracked-files=no
    RESULT_VARIABLE error OUTPUT_VARIABLE dirty OUTPUT_STRIP_TRAILING_WHITESPACE)
  if(NOT error EQUAL 0 OR NOT dirty STREQUAL "")
    message(FATAL_ERROR "Pinned source has tracked changes: ${source}")
  endif()
endfunction()
require_git_pin("${CHIAKI_CORE_SRC}" d15662dce2b301b822911422d3f6dec84da98232)
require_git_pin("${LDC_SRC}" af4d275e6a61ba3da7ed83dec8d2edb63f51a2bc)
require_git_pin("${LDC_SRC}/deps/libjuice" 9924b454794e00237192c799b7d07d9c7b00af2e)
require_git_pin("${LDC_SRC}/deps/libsrtp" d33b8ffb1491a0b4b58a206889f09800cf7310ab)
require_git_pin("${LDC_SRC}/deps/usrsctp" 6a768c4618ca2442cfda21064075f84ff94c1863)
require_git_pin("${LDC_SRC}/deps/plog" 94899e0b926ac1b0f4750bfbd495167b4a6ae9ef)
# Build/log directories can be untracked outside the included source trees.
foreach(repo IN ITEMS "${CHIAKI_CORE_SRC}" "${LDC_SRC}")
  execute_process(COMMAND "${GIT_EXECUTABLE}" -C "${repo}" status --porcelain --untracked-files=all -- src include
    RESULT_VARIABLE error OUTPUT_VARIABLE dirty OUTPUT_STRIP_TRAILING_WHITESPACE)
  if(NOT error EQUAL 0 OR NOT dirty STREQUAL "")
    message(FATAL_ERROR "Pinned source/header tree contains untracked files")
  endif()
endforeach()


function(require_archive name rel)
  set("${name}_SHA256" "" CACHE STRING "Expected hash of trusted isolated ${name} build")
  set(path "${LDC_BUILD}/${rel}")
  if(NOT EXISTS "${path}")
    message(FATAL_ERROR "Static dependency missing: ${rel}")
  endif()
  file(SHA256 "${path}" actual)
  string(TOLOWER "${${name}_SHA256}" expected)
  if(NOT actual STREQUAL expected)
    message(FATAL_ERROR "Static dependency hash mismatch: ${rel}")
  endif()
  add_library("${name}" STATIC IMPORTED)
  set_target_properties("${name}" PROPERTIES IMPORTED_LOCATION "${path}")
endfunction()
if(WIN32)
  # Windows compile/link and unconditional refusal only. Build from verified
  # pins in the same project so no binary archive provenance is assumed.
  set(BUILD_SHARED_LIBS OFF CACHE BOOL "" FORCE)
  set(BUILD_SHARED_DEPS_LIBS OFF CACHE BOOL "" FORCE)
  set(USE_GNUTLS OFF CACHE BOOL "" FORCE)
  set(USE_MBEDTLS OFF CACHE BOOL "" FORCE)
  set(USE_NICE OFF CACHE BOOL "" FORCE)
  set(PREFER_SYSTEM_LIB OFF CACHE BOOL "" FORCE)
  foreach(dep SRTP JUICE USRSCTP PLOG JSON)
    set(USE_SYSTEM_${dep} OFF CACHE BOOL "" FORCE)
  endforeach()
  set(NO_WEBSOCKET ON CACHE BOOL "" FORCE)
  set(NO_MEDIA OFF CACHE BOOL "" FORCE)
  set(NO_EXAMPLES ON CACHE BOOL "" FORCE)
  set(NO_TESTS ON CACHE BOOL "" FORCE)
  set(BUILD_TESTING OFF CACHE BOOL "" FORCE)
  add_subdirectory("${LDC_SRC}" "${CMAKE_CURRENT_BINARY_DIR}/libdatachannel" EXCLUDE_FROM_ALL)
  set(peer_libraries datachannel bcrypt)
  set(thread_source win32.cpp)
  set(random_source win32.cpp)
else()
  require_archive(SD_DATACHANNEL libdatachannel.a)
  require_archive(SD_JUICE deps/libjuice/libjuice.a)
  require_archive(SD_SRTP deps/libsrtp/libsrtp2.a)
  require_archive(SD_SCTP deps/usrsctp/usrsctplib/libusrsctp.a)
  set(peer_libraries SD_DATACHANNEL SD_JUICE SD_SRTP SD_SCTP)
  set(thread_source posix.cpp)
  set(random_source posix.cpp)
endif()

set(provider_source "${CHIAKI_CORE_SRC}/src/platform/webrtc/libdatachannel.cpp")
set(generated "${CMAKE_CURRENT_BINARY_DIR}/generated-loopback-provider.cpp")
execute_process(COMMAND "${Python3_EXECUTABLE}" "${CMAKE_CURRENT_SOURCE_DIR}/prepare_provider.py"
  --source "${provider_source}" --output "${generated}"
  RESULT_VARIABLE generation_result)
if(NOT generation_result EQUAL 0)
  message(FATAL_ERROR "Restricted provider generation failed")
endif()

# Executable only, not a reusable service client or application DLL.
# The other upstream components here are local runtime and pure audio code.
add_executable(synthetic_loopback_peer
  loopback_peer_test.cpp "${generated}"
  "${CHIAKI_CORE_SRC}/src/platform/threading/provider.cpp"
  "${CHIAKI_CORE_SRC}/src/platform/threading/${thread_source}"
  "${CHIAKI_CORE_SRC}/src/platform/clock/steady.cpp"
  "${CHIAKI_CORE_SRC}/src/platform/random/${random_source}"
  "${CHIAKI_CORE_SRC}/src/core/party/model/audio_level.cpp"
  "${CHIAKI_CORE_SRC}/src/core/media/adapters/voice_encoder.cpp"
  "${CHIAKI_CORE_SRC}/src/core/media/adapters/audio_decoder.cpp"
  "${CHIAKI_CORE_SRC}/src/core/media/adapters/audio_output_layout.cpp")
target_include_directories(synthetic_loopback_peer PRIVATE
  "${CHIAKI_CORE_SRC}" "${CHIAKI_CORE_SRC}/include" "${LDC_SRC}/include")
target_compile_definitions(synthetic_loopback_peer PRIVATE RTC_ENABLE_MEDIA=1 RTC_ENABLE_WEBSOCKET=0 RTC_STATIC)
target_link_libraries(synthetic_loopback_peer PRIVATE
  ${peer_libraries} OpenSSL::SSL OpenSSL::Crypto
  Threads::Threads SD_OPUS "${CMAKE_DL_LIBS}")

if(WIN32)
  target_compile_definitions(synthetic_loopback_peer PRIVATE NOMINMAX WIN32_LEAN_AND_MEAN)
endif()
