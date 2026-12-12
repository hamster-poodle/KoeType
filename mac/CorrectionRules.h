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
// Literal, longest-first matches. The engine receives a whole spelling group for each occurrence.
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
// Each row is either a final index or a permutation of one registered group. Validate
// the entire reply before exposing choices, drawn only from the saved groups.
static NSArray<NSDictionary *> *rankedSegments(NSArray<NSDictionary *> *segments, NSArray *choices) {
    if (!choices.count || choices.count!=suggestionCount(segments)) return nil;
    NSMutableArray *out = [NSMutableArray array];
    NSUInteger n=0;
    for (NSDictionary *s in segments) {
        NSArray *options = s[@"options"];
        if (!options) { [out addObject:s]; continue; }
        NSArray *row=choices[n++];
        if (![row isKindOfClass:NSArray.class] || (row.count!=1 && row.count!=options.count) || row.count>32) return nil;
        NSMutableIndexSet *seen=[NSMutableIndexSet indexSet];
        NSMutableArray *ranked=[NSMutableArray array];
        for (id pick in row) {
            if (![pick isKindOfClass:NSNumber.class] || CFGetTypeID((__bridge CFTypeRef)pick)==CFBooleanGetTypeID() ||
                [pick doubleValue]!=[pick integerValue] || [pick integerValue]<0 || [pick unsignedIntegerValue]>=options.count ||
                [seen containsIndex:[pick unsignedIntegerValue]]) return nil;
            [seen addIndex:[pick unsignedIntegerValue]];
            [ranked addObject:options[[pick unsignedIntegerValue]]];
        }
        [out addObject:ranked.count==1 ? @{@"text":ranked[0]} : @{@"text":ranked[0],@"options":ranked}];
    }
    return out;
}

static BOOL kanaLetter(unichar c) { return (c>=0x3041 && c<=0x3096) || c==0x30fc; }

// Keep short greetings and already mixed Japanese on the fast path.
static BOOL kanaUtterance(NSString *text) {
    if (text.length<12 || text.length>512) return NO;
    NSUInteger count=0;
    NSCharacterSet *punctuation=[NSCharacterSet characterSetWithCharactersInString:@"。、！？…「」『』（）.,!?"];
    for (NSUInteger i=0;i<text.length;i++) {
        unichar c=[text characterAtIndex:i];
        if (kanaLetter(c)) count++;
        else if (![punctuation characterIsMember:c] && ![NSCharacterSet.whitespaceAndNewlineCharacterSet characterIsMember:c]) return NO;
    }
    return count>=12;
}

// A recovered reading may change only kana runs. Re-match locally so even a
// malformed reply can never supply the words shown in the candidate strip.
static NSArray *kanaPlan(NSString *raw, NSArray *groups, id reply) {
    if (![reply isKindOfClass:NSDictionary.class]) return nil;
    NSString *text=reply[@"text"];
    NSArray *ranks=reply[@"ranks"];
    if (![text isKindOfClass:NSString.class] || ![ranks isKindOfClass:NSArray.class] ||
        !text.length || text.length>raw.length*2) return nil;
    NSUInteger i=0, j=0;
    BOOL hasKanji=NO;
    while (i<raw.length) {
        if (!kanaLetter([raw characterAtIndex:i])) {
            if (j>=text.length || [raw characterAtIndex:i++]!=[text characterAtIndex:j++]) return nil;
            continue;
        }
        while (i<raw.length && kanaLetter([raw characterAtIndex:i])) i++;
        NSUInteger start=j;
        while (j<text.length) {
            unichar c=[text characterAtIndex:j];
            if (c>=0x4e00 && c<=0x9fff) hasKanji=YES;
            else if (!kanaLetter(c) && c!=0x3005 && c!=0x30f6) break;
            j++;
        }
        if (j==start) return nil;
    }
    if (j!=text.length || !hasKanji) return nil;
    NSArray *segments=ruleSegments(text,groups);
    if (!ranks.count && !suggestionCount(segments)) return segments;
    return rankedSegments(segments,ranks);
}
