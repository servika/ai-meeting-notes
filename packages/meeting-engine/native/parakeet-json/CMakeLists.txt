set(TARGET parakeet-json)
add_executable(${TARGET} parakeet-json.cpp)

include(DefaultTargetOptions)

target_link_libraries(${TARGET} PRIVATE common json_cpp parakeet ${CMAKE_THREAD_LIBS_INIT})
