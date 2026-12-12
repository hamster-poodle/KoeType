// AX positions use a top-left origin on the primary display. Only query geometry:
// the text displayed by the strip comes from this recording, never from the field.
static NSRect spellingAnchor(AXUIElementRef field) {
    CFTypeRef range=NULL, bounds=NULL;
    CGRect rect=CGRectZero;
    if (AXUIElementCopyAttributeValue(field,kAXSelectedTextRangeAttribute,&range)==kAXErrorSuccess) {
        if (AXUIElementCopyParameterizedAttributeValue(field,kAXBoundsForRangeParameterizedAttribute,range,&bounds)==kAXErrorSuccess) {
            if (CFGetTypeID(bounds)==AXValueGetTypeID()) AXValueGetValue(bounds,kAXValueCGRectType,&rect);
            CFRelease(bounds);
        }
        CFRelease(range);
    }
    if (rect.size.height<=0) {
        CFTypeRef pos=NULL, size=NULL;
        if (AXUIElementCopyAttributeValue(field,kAXPositionAttribute,&pos)==kAXErrorSuccess &&
            AXUIElementCopyAttributeValue(field,kAXSizeAttribute,&size)==kAXErrorSuccess &&
            CFGetTypeID(pos)==AXValueGetTypeID() && CFGetTypeID(size)==AXValueGetTypeID()) {
            AXValueGetValue(pos,kAXValueCGPointType,&rect.origin);
            AXValueGetValue(size,kAXValueCGSizeType,&rect.size);
        }
        if (pos) CFRelease(pos);
        if (size) CFRelease(size);
    }
    if (rect.size.height<=0 || rect.size.height>160) return NSZeroRect;
    rect.origin.y=NSMaxY(NSScreen.screens.firstObject.frame)-CGRectGetMaxY(rect);
    rect.size.width=1;
    return rect;
}

// Nonactivating, including on the first click. Return is consumed through key-up,
// so a held key cannot confirm two words or submit the destination form.
@interface SpellingStrip : NSView
@property(strong) NSPanel *popup;
@property(strong) NSArray<NSDictionary *> *plan;
@property(strong) NSMutableArray<NSString *> *parts;
@property(copy) NSString *original;
@property(copy) BOOL (^currentTarget)(void);
@property(copy) void (^complete)(NSString *);
@property(strong) NSTimer *watch;
@property NSUInteger active;
@property NSInteger index, first, count, pressed;
@property UInt32 returnKey;
@property NSRect anchor, area, line, tray, wordRect;
@property CGFloat cell, edge;
@property(copy) NSString *before, *after;
- (void)key:(UInt32)key down:(BOOL)down;
- (void)dismiss;
@end

@implementation SpellingStrip {
    EventHotKeyRef _keys[7];
}
- (BOOL)isFlipped { return YES; }
- (BOOL)acceptsFirstMouse:(NSEvent *)event { return YES; }
- (BOOL)needsPanelToBecomeKey { return NO; }
- (NSArray<NSString *> *)words { return self.plan[self.active][@"options"]; }
- (void)showAt:(NSRect)anchor {
    self.anchor=anchor;
    NSScreen *screen=NSScreen.mainScreen;
    for (NSScreen *s in NSScreen.screens) if (NSIntersectsRect(s.frame,anchor)) { screen=s; break; }
    self.area=screen.visibleFrame;
    self.parts=[[self.plan valueForKey:@"text"] mutableCopy];
    self.popup=[[NSPanel alloc] initWithContentRect:NSMakeRect(0,0,1,1)
        styleMask:NSWindowStyleMaskBorderless|NSWindowStyleMaskNonactivatingPanel backing:NSBackingStoreBuffered defer:NO];
    self.popup.opaque=NO;
    self.popup.backgroundColor=NSColor.clearColor;
    self.popup.hasShadow=YES;
    self.popup.hidesOnDeactivate=NO;
    self.popup.becomesKeyOnlyIfNeeded=YES;
    self.popup.level=NSPopUpMenuWindowLevel;
    self.popup.collectionBehavior=NSWindowCollectionBehaviorMoveToActiveSpace|NSWindowCollectionBehaviorFullScreenAuxiliary;
    self.popup.contentView=self;
    const UInt32 keys[]={kVK_Return,kVK_ANSI_KeypadEnter,kVK_LeftArrow,kVK_RightArrow,kVK_UpArrow,kVK_DownArrow,kVK_Space};
    for (int i=0;i<7;i++) {
        EventHotKeyID code={'KoeT',0x100+keys[i]};
        if (RegisterEventHotKey(keys[i],0,code,GetApplicationEventTarget(),0,&_keys[i])!=noErr && i==0) {
            self.complete(nil);
            return;
        }
    }
    self.active=0;
    [self advance];
    [self.popup orderFrontRegardless];
    __weak SpellingStrip *weak=self;
    self.watch=[NSTimer scheduledTimerWithTimeInterval:0.2 repeats:YES block:^(NSTimer *t) {
        SpellingStrip *view=weak;
        if (view && !view.currentTarget()) view.complete(nil);
    }];
}
- (void)dismiss {
    [self.watch invalidate];
    for (int i=0;i<7;i++) if (_keys[i]) { UnregisterEventHotKey(_keys[i]); _keys[i]=NULL; }
    [self.popup orderOut:nil];
    self.popup.contentView=nil;
    self.popup=nil;
}
- (void)advance {
    while (self.active<self.plan.count && !self.words.count) self.active++;
    if (self.active==self.plan.count) {
        self.complete([self.parts componentsJoinedByString:@""]);
        return;
    }
    self.index=self.first=0;
    self.pressed=-1;
    CGFloat limit=MIN(640,self.area.size.width-16);
    CGFloat cell=74;
    for (NSString *s in self.words) cell=MAX(cell,ceil([s sizeWithAttributes:spellingStyle(YES,NO)].width)+34);
    self.cell=MIN(limit-70,cell);
    self.edge=self.cell*self.words.count+10>limit ? 30 : 0;
    self.count=MIN((NSInteger)self.words.count,(NSInteger)((limit-2*self.edge-10)/self.cell));
    [self arrange];
}
static NSDictionary *spellingStyle(BOOL strong, BOOL inverse) {
    NSColor *color=inverse ? NSColor.whiteColor : strong ? [NSColor colorWithWhite:.12 alpha:1] : [NSColor colorWithWhite:.36 alpha:1];
    return @{NSFontAttributeName: [NSFont systemFontOfSize:strong ? 17 : 16 weight:strong ? NSFontWeightSemibold : NSFontWeightRegular],
             NSForegroundColorAttributeName:color};
}
static NSString *spellingFragment(NSString *s, CGFloat width, BOOL tail) {
    NSDictionary *attributes=spellingStyle(NO,NO);
    if ([s sizeWithAttributes:attributes].width<=width) return s;
    NSUInteger len=MIN(s.length,40);
    while (len>0) {
        NSRange range=[s rangeOfComposedCharacterSequencesForRange:NSMakeRange(tail ? s.length-len : 0,len)];
        NSString *part=[s substringWithRange:range];
        part=tail ? [@"…" stringByAppendingString:part] : [part stringByAppendingString:@"…"];
        if ([part sizeWithAttributes:attributes].width<=width) return part;
        len--;
    }
    return @"";
}
- (void)arrange {
    NSString *left=[[self.parts subarrayWithRange:NSMakeRange(0,self.active)] componentsJoinedByString:@""];
    NSString *right=[[self.parts subarrayWithRange:NSMakeRange(self.active+1,self.parts.count-self.active-1)] componentsJoinedByString:@""];
    CGFloat limit=MIN(640,self.area.size.width-16);
    CGFloat word=MIN(limit-24,ceil([self.words[self.index] sizeWithAttributes:spellingStyle(YES,NO)].width));
    CGFloat space=limit-word-24;
    self.before=spellingFragment(left,MAX(space/2,space-ceil([right sizeWithAttributes:spellingStyle(NO,NO)].width)),YES);
    CGFloat prefix=ceil([self.before sizeWithAttributes:spellingStyle(NO,NO)].width);
    self.after=spellingFragment(right,space-prefix,NO);
    CGFloat width=prefix+word+ceil([self.after sizeWithAttributes:spellingStyle(NO,NO)].width)+24;
    CGFloat tray=self.cell*self.count+2*self.edge+10;
    CGFloat offset=round(MAX(width-limit,MIN(limit-tray,12+prefix+word/2-5-self.edge-self.cell/2)));
    self.line=NSMakeRect(MAX(0,-offset),0,width,36);
    self.wordRect=NSMakeRect(NSMinX(self.line)+12+prefix,0,word,36);
    self.tray=NSMakeRect(MAX(0,offset),41,tray,48);
    CGFloat total=MAX(NSMaxX(self.line),NSMaxX(self.tray));
    NSRect area=self.area;
    CGFloat x=NSMinX(self.anchor)-NSMinX(self.line), y=NSMinY(self.anchor)-95;
    if (NSIsEmptyRect(self.anchor)) { x=NSMidX(area)-total/2; y=NSMinY(area)+12; }
    else if (y<NSMinY(area)) y=NSMaxY(self.anchor)+6;
    x=MAX(NSMinX(area),MIN(x,NSMaxX(area)-total));
    y=MAX(NSMinY(area),MIN(y,NSMaxY(area)-89));
    [self.popup setFrame:NSMakeRect(round(x),round(y),total,89) display:YES];
    [self.popup invalidateShadow];
    self.needsDisplay=YES;
    self.accessibilityLabel=[NSString stringWithFormat:@"%@%@%@",self.before,self.words[self.index],self.after];
}
- (void)moveBy:(NSInteger)step {
    NSInteger n=self.words.count;
    self.index=(self.index+step+n)%n;
    self.first=MIN(self.index,MAX(self.first,self.index-self.count+1));
    [self arrange];
}
- (void)choose:(NSInteger)i {
    if (!self.popup || !self.currentTarget()) { if (self.popup) self.complete(nil); return; }
    self.parts[self.active]=self.words[i];
    self.active++;
    [self advance];
}
- (void)key:(UInt32)key down:(BOOL)down {
    if (!self.popup) return;
    if (!self.currentTarget()) { self.complete(nil); return; }
    if (key==kVK_Return || key==kVK_ANSI_KeypadEnter) {
        if (down) self.returnKey=key+1;
        else if (self.returnKey==key+1) { self.returnKey=0; [self choose:self.index]; }
    } else if (down && !self.returnKey) {
        [self moveBy:key==kVK_LeftArrow || key==kVK_UpArrow ? -1 : 1];
    }
}
- (NSRect)cellAt:(NSInteger)i {
    return NSMakeRect(NSMinX(self.tray)+5+self.edge+i*self.cell,46,self.cell,38);
}
- (NSInteger)hit:(NSPoint)p {
    if (!NSPointInRect(p,self.tray)) return -1;
    if (self.edge && p.x<NSMinX([self cellAt:0])) return -2;
    if (self.edge && p.x>=NSMaxX([self cellAt:self.count-1])) return -3;
    for (NSInteger i=0;i<self.count;i++) if (NSPointInRect(p,[self cellAt:i])) return self.first+i;
    return -1;
}
- (void)mouseDown:(NSEvent *)e { self.pressed=[self hit:[self convertPoint:e.locationInWindow fromView:nil]]; }
- (void)mouseUp:(NSEvent *)e {
    NSInteger hit=[self hit:[self convertPoint:e.locationInWindow fromView:nil]];
    if (self.returnKey || self.pressed!=hit) return;
    self.pressed=-1;
    if (hit>=0) [self choose:hit];
    else if (hit< -1) [self moveBy:hit== -2 ? -1 : 1];
}
static void spellingLabel(NSString *s, NSRect rect, BOOL strong, BOOL inverse) {
    NSMutableDictionary *style=[spellingStyle(strong,inverse) mutableCopy];
    NSMutableParagraphStyle *para=[NSMutableParagraphStyle new];
    para.alignment=NSTextAlignmentCenter;
    para.lineBreakMode=NSLineBreakByTruncatingTail;
    style[NSParagraphStyleAttributeName]=para;
    CGFloat height=ceil([s sizeWithAttributes:style].height);
    [s drawInRect:NSMakeRect(rect.origin.x,round(NSMidY(rect)-height/2),rect.size.width,height) withAttributes:style];
}
- (void)drawRect:(NSRect)dirty {
    if (!self.popup || self.active>=self.plan.count) return;
    NSColor *paper=[NSColor colorWithSRGBRed:1 green:.99 blue:.97 alpha:1];
    [paper setFill];
    [[NSBezierPath bezierPathWithRoundedRect:self.line xRadius:9 yRadius:9] fill];
    [[NSColor colorWithWhite:.78 alpha:1] setStroke];
    [[NSBezierPath bezierPathWithRoundedRect:NSInsetRect(self.line,.5,.5) xRadius:9 yRadius:9] stroke];
    spellingLabel(self.before,NSMakeRect(NSMinX(self.line)+12,0,NSMinX(self.wordRect)-NSMinX(self.line)-12,36),NO,NO);
    spellingLabel(self.words[self.index],self.wordRect,YES,NO);
    spellingLabel(self.after,NSMakeRect(NSMaxX(self.wordRect),0,NSMaxX(self.line)-NSMaxX(self.wordRect)-12,36),NO,NO);
    [[NSColor colorWithSRGBRed:.76 green:.26 blue:.18 alpha:1] setFill];
    NSRectFill(NSMakeRect(NSMinX(self.wordRect),30,self.wordRect.size.width,2));
    CGFloat x=NSMaxX(self.wordRect);
    NSUInteger length=0;
    for (NSUInteger i=self.active+1;i<self.parts.count;i++) {
        length+=self.parts[i].length;
        if (length>self.after.length || (length==self.after.length && [self.after hasSuffix:@"…"])) break;
        CGFloat end=NSMaxX(self.wordRect)+[[self.after substringToIndex:length] sizeWithAttributes:spellingStyle(NO,NO)].width;
        if (self.plan[i][@"options"]) {
            NSBezierPath *dots=[NSBezierPath bezierPath];
            [dots setLineDash:(CGFloat[]){1,2} count:2 phase:0];
            [dots moveToPoint:NSMakePoint(x,31)];
            [dots lineToPoint:NSMakePoint(end,31)];
            [[NSColor colorWithWhite:.36 alpha:1] setStroke];
            [dots stroke];
        }
        x=end;
    }
    [[NSColor colorWithSRGBRed:.157 green:.161 blue:.173 alpha:1] setFill];
    [[NSBezierPath bezierPathWithRoundedRect:self.tray xRadius:14 yRadius:14] fill];
    if (self.edge) {
        spellingLabel(@"‹",NSMakeRect(NSMinX(self.tray),41,self.edge,48),YES,YES);
        spellingLabel(@"›",NSMakeRect(NSMaxX(self.tray)-self.edge,41,self.edge,48),YES,YES);
    }
    for (NSInteger i=0;i<self.count;i++) {
        NSRect rect=[self cellAt:i];
        BOOL selected=self.first+i==self.index;
        if (selected) {
            [paper setFill];
            [[NSBezierPath bezierPathWithRoundedRect:rect xRadius:10 yRadius:10] fill];
            rect.size.width-=17;
            CGFloat x=NSMidX(rect)+MIN(rect.size.width,self.wordRect.size.width)/2;
            spellingLabel(@"↵",NSMakeRect(x+2,rect.origin.y,19,rect.size.height),NO,NO);
        }
        spellingLabel(self.words[self.first+i],rect,selected,!selected);
    }
}
@end
