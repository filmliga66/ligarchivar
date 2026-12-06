SDK := dng_sdk_1_7_1/dng_sdk/source
SOURCES := $(filter-out $(addprefix $(SDK)/,dng_validate.cpp dng_update_meta.cpp dng_xmp_sdk.cpp),$(wildcard $(SDK)/*.cpp))
OBJECTS := $(SOURCES:$(SDK)/%.cpp=build/%.o)
CPPFLAGS += -I$(SDK) -DqLinux=1 -DqDNGThreadSafe=1 -DqDNGUseXMP=0 -DqDNGUseLibJPEG=1 -DAdobePrivate=0
CXXFLAGS += -O2 -std=c++20 -pthread
LDLIBS += -lraw -ljpeg -ljxl -ljxl_threads -lz

ligarchivar-dng: build/convert.o $(OBJECTS)
	$(CXX) $(CXXFLAGS) $(LDFLAGS) -o $@ $^ $(LDLIBS)

.PHONY: check
check: build/bayer-pattern-test
	./build/bayer-pattern-test

build:
	mkdir -p $@

build/convert.o: convert.cpp bayer-pattern.h | build
	$(CXX) $(CPPFLAGS) $(CXXFLAGS) -c $< -o $@

build/bayer-pattern-test: bayer-pattern-test.cpp bayer-pattern.h | build
	$(CXX) $(CXXFLAGS) $(LDFLAGS) -o $@ $< -lraw

build/%.o: $(SDK)/%.cpp | build
	$(CXX) $(CPPFLAGS) $(CXXFLAGS) -c $< -o $@
