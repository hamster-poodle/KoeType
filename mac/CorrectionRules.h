// Spelling groups: every member is an equal spelling of the others, so any of them matches and any can be chosen.
// A spelling belongs to at most one group; groups that share a spelling are merged.
static NSArray<NSArray<NSString *> *> *normalizeGroups(id groups) {
    NSMutableArray<NSMutableOrderedSet<NSString *> *> *sets = [NSMutableArray array];
    if (![groups isKindOfClass:NSArray.class]) return @[];
    for (id group in groups) {
        if (![group isKindOfClass:NSArray.class]) continue;
        NSMutableOrderedSet *members = [NSMutableOrderedSet orderedSet];
        for (id s in group)
            if ([s isKindOfClass:NSString.class] &&
                [s stringByTrimmingCharactersInSet:NSCharacterSet.whitespaceAndNewlineCharacterSet].length) [members addObject:s];
        if (members.count < 2) continue;
        NSMutableOrderedSet *into = nil;
        for (NSMutableOrderedSet *existing in [sets copy]) {
            if (![existing intersectsOrderedSet:members]) continue;
            if (!into) { into = existing; continue; }
            [into unionOrderedSet:existing];
            [sets removeObjectIdenticalTo:existing];
        }
        if (into) [into unionOrderedSet:members]; else [sets addObject:members];
    }
    NSMutableArray *out = [NSMutableArray array];
    for (NSOrderedSet *s in sets) [out addObject:s.array];
    return out;
}
// Saved groups plus the pairs saved before groups existed (each pair is a group of two).
static NSArray<NSArray<NSString *> *> *storedGroups(NSUserDefaults *prefs) {
    NSMutableArray *all = [NSMutableArray array];
    id groups = [prefs objectForKey:@"groups"];
    if ([groups isKindOfClass:NSArray.class]) [all addObjectsFromArray:groups];
    NSDictionary *pairs = [prefs dictionaryForKey:@"dictionary"];
    for (id from in pairs) [all addObject:@[from, pairs[from]]];
    return normalizeGroups(all);
}
static void saveGroups(NSUserDefaults *prefs, NSArray *groups) {
    [prefs setObject:normalizeGroups(groups) forKey:@"groups"];
    [prefs removeObjectForKey:@"dictionary"];
}
// Literal, longest-first matches of any spelling. Plain text is {text}; a match is {text, options} where options
// is its whole group and the recognized spelling stays chosen unless the user picks another.
static NSArray<NSDictionary *> *ruleSegments(NSString *text, NSArray<NSArray<NSString *> *> *groups) {
    NSMutableDictionary<NSString *, NSArray *> *groupOf = [NSMutableDictionary dictionary];
    for (NSArray *g in normalizeGroups(groups)) for (NSString *s in g) groupOf[s] = g;
    if (!groupOf.count || !text.length) return text.length ? @[@{@"text":text}] : @[];
    NSArray *keys = [groupOf.allKeys sortedArrayUsingComparator:^NSComparisonResult(NSString *a, NSString *b) {
        return a.length > b.length ? NSOrderedAscending : a.length < b.length ? NSOrderedDescending : [a compare:b];
    }];
    NSMutableArray *out = [NSMutableArray array];
    NSUInteger i=0, unmatched=0;
    while (i<text.length) {
        NSString *match=nil;
        for (NSString *key in keys) {
            if (key.length<=text.length-i &&
                [text compare:key options:NSLiteralSearch range:NSMakeRange(i,key.length)]==NSOrderedSame) {match=key;break;}
        }
        if (!match) {i++;continue;}
        if (i>unmatched) [out addObject:@{@"text":[text substringWithRange:NSMakeRange(unmatched,i-unmatched)]}];
        [out addObject:@{@"text":match, @"options":groupOf[match]}];
        i+=match.length; unmatched=i;
    }
    if (unmatched<text.length) [out addObject:@{@"text":[text substringFromIndex:unmatched]}];
    return out;
}
static NSUInteger suggestionCount(NSArray<NSDictionary *> *segments) {
    NSUInteger n=0;
    for (NSDictionary *s in segments) if (s[@"options"]) n++;
    return n;
}
static BOOL validChoice(id pick, NSArray *options) {
    return [pick isKindOfClass:NSNumber.class] && CFGetTypeID((__bridge CFTypeRef)pick)!=CFBooleanGetTypeID() &&
           [pick doubleValue]==[pick integerValue] && [pick integerValue]>=0 && [pick unsignedIntegerValue]<options.count;
}
// Each non-null model decision fixes one registered spelling. Never rescan
// that spelling: only still-unresolved segments retain their options.
static NSArray<NSDictionary *> *applyDecisions(NSArray<NSDictionary *> *segments, NSArray *choices) {
    if (!choices.count || choices.count!=suggestionCount(segments)) return segments;
    NSMutableArray *out=[segments mutableCopy];
    NSUInteger n=0;
    for (NSUInteger i=0; i<segments.count; i++) {
        NSArray *options=segments[i][@"options"];
        if (!options) continue;
        id pick=choices[n++];
        if (pick==NSNull.null) continue;
        if (!validChoice(pick,options)) return segments;
        out[i]=@{@"text":options[[pick unsignedIntegerValue]]};
    }
    return out;
}
// choices[i] is the index in the i-th match's group; anything else keeps the recognized spelling.
static NSString *chosenText(NSArray<NSDictionary *> *segments, NSArray *choices) {
    NSMutableString *out = [NSMutableString string];
    NSUInteger n=0;
    for (NSDictionary *s in segments) {
        NSArray *options = s[@"options"];
        id c = options && n<choices.count ? choices[n] : nil;
        if (options) n++;
        NSInteger pick = [c isKindOfClass:NSNumber.class] ? [c integerValue] : -1;
        [out appendString:pick>=0 && pick<(NSInteger)options.count ? options[pick] : s[@"text"]];
    }
    return out;
}
