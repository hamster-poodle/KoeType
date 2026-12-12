#import <CoreAudio/CoreAudio.h>
// Hold only the property we changed, on the original physical output.
typedef struct {
    AudioDeviceID device;
    AudioObjectPropertyAddress property;
    UInt32 previous;
} OutputLease;
static OutputLease muteDefaultOutput(void) {
    OutputLease lease = {0};
    AudioObjectPropertyAddress addr = { kAudioHardwarePropertyDefaultOutputDevice, kAudioObjectPropertyScopeGlobal, 0 };
    AudioDeviceID dev = 0;
    UInt32 n = sizeof(dev);
    if (AudioObjectGetPropertyData(kAudioObjectSystemObject, &addr, 0, NULL, &n, &dev) || !dev) return lease;
    for (int i=0; i<2; i++) {
        BOOL volume = i == 1;
        addr = (AudioObjectPropertyAddress){volume ? kAudioDevicePropertyVolumeScalar : kAudioDevicePropertyMute,
                                             kAudioDevicePropertyScopeOutput, 0};
        Boolean writable = false;
        UInt32 value, desired = volume ? 0 : 1;
        n = sizeof(value);
        if (!AudioObjectHasProperty(dev, &addr) || AudioObjectIsPropertySettable(dev,&addr,&writable) || !writable ||
            AudioObjectGetPropertyData(dev,&addr,0,NULL,&n,&value)) continue;
        if (value == desired) return lease;
        if (!AudioObjectSetPropertyData(dev,&addr,0,NULL,n,&desired)) return (OutputLease){dev,addr,value};
    }
    return lease;
}
static void restoreOutput(OutputLease *lease) {
    if (!lease->device) return;
    UInt32 n = sizeof(UInt32), value;
    UInt32 muted = lease->property.mSelector == kAudioDevicePropertyMute ? 1 : 0;
    if (!AudioObjectGetPropertyData(lease->device,&lease->property,0,NULL,&n,&value) && value == muted)
        AudioObjectSetPropertyData(lease->device,&lease->property,0,NULL,n,&lease->previous);
    lease->device = 0;
}
