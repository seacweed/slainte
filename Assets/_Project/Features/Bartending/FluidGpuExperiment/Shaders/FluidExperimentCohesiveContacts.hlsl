// Local ice contact stabilization for the cohesive liquid solver.
// Eight constraints bound cost. Selection is by penetration, then geometric keys, rather
// than boundary enumeration order. A particle does not shrink to fit an impossible gap.
#define COHESIVE_CONTACT_CAPACITY 8
struct CohesiveContact
{
    float2 normal;
    float2 velocity;
    float2 anchor;
    float penetration;
    uint flags;
};

// Private to this shader invocation. Passing these arrays through inout and
// nested value parameters makes FXC copy them at every insertion and projection.
// Only entries below count are live. Both kernels gather before reading them.
// FXC allocates one indexable float4 per struct field. Two vectors hold
// the exact eight components, including integer flags without a float conversion.
static float4 contactNormalVelocity[COHESIVE_CONTACT_CAPACITY];
static uint4 contactGeometryFlags[COHESIVE_CONTACT_CAPACITY];
static float4 cohesivePlanes[COHESIVE_CONTACT_CAPACITY];

CohesiveContact LoadCohesiveContact(int i)
{
    CohesiveContact c;
    c.normal = contactNormalVelocity[i].xy;
    c.velocity = contactNormalVelocity[i].zw;
    c.anchor = asfloat(contactGeometryFlags[i].xy);
    c.penetration = asfloat(contactGeometryFlags[i].z);
    c.flags = contactGeometryFlags[i].w;
    return c;
}

void StoreCohesiveContact(int i, CohesiveContact c)
{
    contactNormalVelocity[i] = float4(c.normal, c.velocity);
    contactGeometryFlags[i] = uint4(asuint(c.anchor), asuint(c.penetration), c.flags);
}

bool CohesiveContactBefore(CohesiveContact a, CohesiveContact b)
{
    if (a.penetration != b.penetration) return a.penetration > b.penetration;
    if (a.normal.x != b.normal.x) return a.normal.x < b.normal.x;
    if (a.normal.y != b.normal.y) return a.normal.y < b.normal.y;
    if (a.anchor.x != b.anchor.x) return a.anchor.x < b.anchor.x;
    if (a.anchor.y != b.anchor.y) return a.anchor.y < b.anchor.y;
    if (a.velocity.x != b.velocity.x) return a.velocity.x < b.velocity.x;
    if (a.velocity.y != b.velocity.y) return a.velocity.y < b.velocity.y;
    return a.flags < b.flags;
}

void InsertCohesiveContact(CohesiveContact candidate, inout int count)
{
    if (count == 0)
    {
        StoreCohesiveContact(0, candidate);
        count = 1;
        return;
    }
    int slot = -1;
    // Coplanar neighboring segments are one constraint; different moving surfaces
    // retain distinct velocity constraints even when their normals coincide.
    [loop] for (int i = 0; i < count; i++)
    {
        CohesiveContact existing = LoadCohesiveContact(i);
        if (dot(candidate.normal, existing.normal) > .99999
            && dot(candidate.velocity - existing.velocity, candidate.velocity - existing.velocity) < 1e-10)
        {
            if (!CohesiveContactBefore(candidate, existing)) return;
            slot = i;
            break;
        }
    }
    if (slot < 0)
    {
        if (count < COHESIVE_CONTACT_CAPACITY) slot = count++;
        else
        {
            slot = count - 1;
            if (!CohesiveContactBefore(candidate, LoadCohesiveContact(slot))) return;
        }
    }
    // Replacement always outranks the previous occupant. The prefix alone can move.
    [loop] while (slot > 0)
    {
        CohesiveContact adjacent = LoadCohesiveContact(slot - 1);
        if (!CohesiveContactBefore(candidate, adjacent)) break;
        StoreCohesiveContact(slot, adjacent);
        slot--;
    }
    StoreCohesiveContact(slot, candidate);
}

// Ice is a filled closed solid, unlike a two-sided wall or thin glass shard.
// A particle caught inside it must leave through the nearest face; collecting
// inward normals from several faces traps and compresses it into a liquid jet.
bool InteriorIceContact(uint first, uint end, float2 position, out CohesiveContact contact)
{
    contact = (CohesiveContact)0;
    bool inside = false;
    float nearestSquare = 1e30, nearestT = 0;
    uint nearest = first;
    float2 nearestPoint = position;
    [loop] for (uint i = first; i < end; i++)
    {
        BoundarySegment edge = _Boundaries[i];
        if ((edge.flags & 512u) == 0u) continue;
        if ((edge.a.y > position.y) != (edge.b.y > position.y))
            if (position.x < (edge.b.x - edge.a.x) * (position.y - edge.a.y)
                / (edge.b.y - edge.a.y) + edge.a.x) inside = !inside;
        float t;
        float2 closest = ClosestPointOnSegment(position, edge.a, edge.b, t);
        float square = dot(position - closest, position - closest);
        if (square < nearestSquare)
        { nearestSquare = square; nearest = i; nearestPoint = closest; nearestT = t; }
    }
    if (!inside) return false;
    BoundarySegment boundary = _Boundaries[nearest];
    float distance = sqrt(nearestSquare);
    float2 edgeDirection = boundary.b - boundary.a;
    contact.normal = distance > 1e-7 ? (nearestPoint - position) / distance
        : normalize(float2(-edgeDirection.y, edgeDirection.x));
    contact.anchor = nearestPoint;
    contact.penetration = _ParticleRadius + distance;
    contact.velocity = lerp(boundary.velocityA, boundary.velocityB, nearestT);
    contact.flags = boundary.flags;
    return true;
}

int GatherCohesiveContacts(float2 referencePosition, float2 position, uint vesselId, bool preserveSide,
    out bool hasIce)
{
    int count = 0;
    hasIce = false;
    float contactDistance = _ParticleRadius * 1.1;
    float searchRadius = contactDistance + (preserveSide ? length(position - referencePosition) : 0.0);
#if !defined(PHYSICSLAB_LINEAR_BOUNDARIES)
    // Only a loose solid or shard can activate this solver. Skip gathering
    // the vessel walls when none of those groups intersects the search box.
    bool nearby = false;
    [loop] for (int g = 0; g < _BoundaryGroupCount; g++)
    {
        BoundaryGroup bounds = _BoundaryGroups[g];
        if (bounds.first >= bounds.end || any(position - searchRadius > bounds.maxPosition)
            || any(position + searchRadius < bounds.minPosition)) continue;
        if ((_Boundaries[bounds.first].flags & 4u) != 0u) { nearby = true; break; }
    }
    if (!nearby) return 0;
#endif
    [loop] for (int group = 0; group < _BoundaryGroupCount; group++)
    {
        uint first, end;
#if defined(PHYSICSLAB_LINEAR_BOUNDARIES)
        // The reference skips culling but still needs each closed solid's range.
        first = _BoundaryGroups[group].first; end = _BoundaryGroups[group].end;
#else
        if (!BoundarySearchRange(group, position - searchRadius, position + searchRadius, false, first, end)) continue;
#endif
        if (first < end && (_Boundaries[first].flags & 512u) != 0u
            && IsBoundaryCompatible(vesselId, _Boundaries[first].vesselId, _Boundaries[first].flags))
        {
            CohesiveContact interior;
            if (InteriorIceContact(first, end, position, interior))
            {
                hasIce = true;
                InsertCohesiveContact(interior, count);
                continue;
            }
        }
        [loop] for (uint boundaryIndex = first; boundaryIndex < end; boundaryIndex++)
        {
            BoundarySegment boundary = _Boundaries[boundaryIndex];
            if (!IsBoundaryCompatible(vesselId, boundary.vesselId, boundary.flags)) continue;
            float edgeT;
            float2 anchor = ClosestPointOnSegment(position, boundary.a, boundary.b, edgeT);
            float2 difference = position - anchor;
            float distance = length(difference);
            float2 edge = boundary.b - boundary.a;
            if (dot(edge, edge) <= 1e-12) continue;
            float previousSide = Cross2D(edge, referencePosition - boundary.a);
            float currentSide = Cross2D(edge, position - boundary.a);
            bool crossed = preserveSide && previousSide * currentSide < 0.0 && edgeT > 0.0 && edgeT < 1.0;
            if (!crossed && distance > contactDistance) continue;
            CohesiveContact candidate;
            candidate.normal = distance > 1e-7 ? difference / distance : normalize(float2(-edge.y, edge.x));
            if (crossed)
                candidate.normal = normalize(float2(-edge.y, edge.x)) * (previousSide >= 0.0 ? 1.0 : -1.0);
            candidate.anchor = anchor;
            candidate.penetration = _ParticleRadius - dot(position - anchor, candidate.normal);
            candidate.velocity = lerp(boundary.velocityA, boundary.velocityB, edgeT);
            candidate.flags = boundary.flags;
            hasIce = hasIce || (boundary.flags & 4u) != 0u;
            InsertCohesiveContact(candidate, count);
        }
    }
    return count;
}


// Use the exponent bits to reject NaN and infinity even with fast math.
static const uint CONTACT_EXPONENT = 0x7f800000u;
static const uint PROJECT_ALL = 0u;
static const uint PROJECT_HARD_ONLY = 1u;
static const uint RELAX_ALL = 2u;

bool CohesiveFeasible(float2 candidate, int count, float slack, uint mode)
{
    if (any((asuint(candidate) & CONTACT_EXPONENT) == CONTACT_EXPONENT)) return false;
    [loop] for (int i = 0; i < count; i++)
    {
        if (mode == PROJECT_HARD_ONLY && cohesivePlanes[i].w > 0) continue;
        if (dot(cohesivePlanes[i].xy, candidate) < cohesivePlanes[i].z - slack * (mode == RELAX_ALL ? 1 : cohesivePlanes[i].w) - .00001) return false;
    }
    return true;
}

void ConsiderCohesiveCandidate(float2 candidate, int count,
    float slack, uint mode, inout bool found, inout float2 best, inout float bestSquare)
{
    float square = dot(candidate, candidate);
    if ((asuint(square) & CONTACT_EXPONENT) == CONTACT_EXPONENT || square > bestSquare || !CohesiveFeasible(candidate, count, slack, mode)) return;
    if (!found || square < bestSquare || candidate.x < best.x || (candidate.x == best.x && candidate.y < best.y))
    {
        found = true; best = candidate; bestSquare = square;
    }
}

bool ClosestCohesiveFeasible(int count, float slack, uint mode, out float2 best)
{
    best = 0;
    if (CohesiveFeasible(0, count, slack, mode)) return true;
    bool found = false;
    float bestSquare = 1e30;
    // In 2D the closest feasible point has zero, one or two active planes.
    [loop] for (int i = 0; i < count; i++)
    {
        if (mode == PROJECT_HARD_ONLY && cohesivePlanes[i].w > 0) continue;
        float ri = cohesivePlanes[i].z - slack * (mode == RELAX_ALL ? 1 : cohesivePlanes[i].w);
        ConsiderCohesiveCandidate(cohesivePlanes[i].xy * ri, count, slack, mode, found, best, bestSquare);
        [loop] for (int j = i + 1; j < count; j++)
        {
            if (mode == PROJECT_HARD_ONLY && cohesivePlanes[j].w > 0) continue;
            float determinant = Cross2D(cohesivePlanes[i].xy, cohesivePlanes[j].xy);
            if (abs(determinant) <= 1e-6) continue;
            float rj = cohesivePlanes[j].z - slack * (mode == RELAX_ALL ? 1 : cohesivePlanes[j].w);
            float2 candidate = float2(ri * cohesivePlanes[j].y - cohesivePlanes[i].y * rj,
                cohesivePlanes[i].x * rj - ri * cohesivePlanes[j].x) / determinant;
            ConsiderCohesiveCandidate(candidate, count, slack, mode, found, best, bestSquare);
        }
    }
    return found;
}

float2 ProjectCohesivePlanes(int count)
{
    float2 best;
    if (ClosestCohesiveFeasible(count, 0, PROJECT_ALL, best)) return best;
    // An impossible ice gap must not relax the containing glass wall too: that
    // pumps liquid through the thin wall. Keep vessel/shard planes hard and allow
    // only ice overlap, without shrinking particles or changing their ml.
    float low = 0, high = 0;
    // Preserve plane order and the original softness flags for the friction pass.
    bool hardFound = ClosestCohesiveFeasible(count, 0, PROJECT_HARD_ONLY, best);
    if (hardFound)
    {
        [loop] for (int soft = 0; soft < count; soft++)
            if (cohesivePlanes[soft].w > 0)
                high = max(high, cohesivePlanes[soft].z - dot(cohesivePlanes[soft].xy, best));
    }
    else
    {
        // Preserve the bounded legacy fallback for incompatible non-ice geometry.
        best = 0;
        [loop] for (int fallback = 0; fallback < count; fallback++)
            high = max(high, cohesivePlanes[fallback].z);
    }
    [loop] for (int iteration = 0; iteration < 8; iteration++)
    {
        float middle = .5 * (low + high);
        float2 candidate;
        if (ClosestCohesiveFeasible(count, middle, hardFound ? PROJECT_ALL : RELAX_ALL, candidate)) { high = middle; best = candidate; }
        else low = middle;
    }
    return best;
}

bool TryProjectCohesiveIceContacts(float2 previous, float2 requested, uint vesselId,
    out float2 corrected, out float iceSpeedBudget)
{
    corrected = requested;
    iceSpeedBudget = -1;
    bool hasIce;
    int count = GatherCohesiveContacts(previous, requested, vesselId, true, hasIce);
    if (!hasIce || count == 0) return false;
    [loop] for (int budgetIndex = 0; budgetIndex < count; budgetIndex++)
    {
        CohesiveContact contact = LoadCohesiveContact(budgetIndex);
        if ((contact.flags & 512u) != 0u)
            iceSpeedBudget = max(iceSpeedBudget, length(contact.velocity));
    }
    [loop] for (int i = 0; i < count; i++)
    {
        CohesiveContact contact = LoadCohesiveContact(i);
        cohesivePlanes[i] = float4(contact.normal, contact.penetration,
            iceSpeedBudget < 0 || (contact.flags & 512u) != 0u ? 1 : 0);
    }
    float2 correction = ProjectCohesivePlanes(count);
    float limit = _ParticleRadius * 2.0 + length(requested - previous);
    float correctionLength = length(correction);
    if (correctionLength > limit) correction *= limit / correctionLength;
    corrected += correction;
    return true;
}

float2 ResolveCohesiveContactVelocity(float2 incoming, float dt, int count)
{
    bool nativeIce = false;
    [loop] for (int native = 0; native < count; native++) nativeIce = nativeIce || (LoadCohesiveContact(native).flags & 512u) != 0u;
    [loop] for (int i = 0; i < count; i++)
    {
        CohesiveContact contact = LoadCohesiveContact(i);
        bool ice = (contact.flags & 512u) != 0u;
        float approach = dot(incoming - contact.velocity, contact.normal);
        float restitution = ice ? 0 : saturate(_WallRestitution);
        float outward = -restitution * min(0.0, approach);
        cohesivePlanes[i] = float4(contact.normal, outward - approach, !nativeIce || ice ? 1 : 0);
    }
    float2 resolved = incoming + ProjectCohesivePlanes(count);
    // Apply the existing friction coefficient once, averaged over active contacts.
    // Reproject afterwards because one contact's tangent can enter a second surface.
    float2 tangentSum = 0;
    [loop] for (int friction = 0; friction < count; friction++)
    {
        CohesiveContact contact = LoadCohesiveContact(friction);
        float2 relative = resolved - contact.velocity;
        tangentSum += relative - contact.normal * dot(relative, contact.normal);
    }
    float2 frictionVelocity = resolved - tangentSum * (TimeScaledBlend(_WallFriction, dt) / max(1, count));
    [loop] for (int constraint = 0; constraint < count; constraint++)
        cohesivePlanes[constraint].z += dot(LoadCohesiveContact(constraint).normal, incoming - frictionVelocity);
    return frictionVelocity + ProjectCohesivePlanes(count);
}

float IcePhysicalSpeedSquare(uint index, LiquidParticle p, float2 predicted, float dt)
{
    float2 beforeGravity = predicted - _Gravity * dt;
    // previousPosition is shifted by split contact repairs; it is not the true
    // height history and must not finance gravity work in a stationary ice gap.
    float work = 2.0 * dot(_Gravity, p.position - _IceStepOriginsRead[index]);
    // Gravity cannot continuously fuel an upward pressure correction at rest.
    // Falling fluid keeps its actual gravitational work and incoming momentum.
    return min(dot(predicted, predicted), max(0.0, dot(beforeGravity, beforeGravity) + work));
}

float IceAvailableSpeedSquare(uint index, LiquidParticle p)
{
    float budget = IcePhysicalSpeedSquare(index, p, _VelocityRead[index], _StreamParticles[index].stepDt);
    int2 origin = GetCell(p.position);
    [loop] for (int y = -1; y <= 1; y++) [loop] for (int x = -1; x <= 1; x++)
    {
        int2 cell = origin + int2(x, y);
        if (!IsCellValid(cell)) continue;
        int j = _GridHeads[GetCellIndex(cell)], guard = 0;
        [loop] while (j >= 0 && guard++ < _ParticleCapacity)
        {
            LiquidParticle other = _Particles[j];
            if (other.active != 0u && other.vesselId == p.vesselId
                && dot(other.position - p.position, other.position - p.position) < _SmoothingRadius * _SmoothingRadius)
                budget = max(budget, IcePhysicalSpeedSquare((uint)j, other, _VelocityRead[j], _StreamParticles[j].stepDt));
            j = _GridNext[j];
        }
    }
    return budget;
}

float2 RegularizeIcePressure(uint index, LiquidParticle p, float2 requested)
{
    // Dense ice can create mutually incompatible density/contact constraints.
    // Limit new relative motion in the incoming neighborhood's frame before the
    // physical wall impulse. Common flow, gravity and fast streams retain momentum.
    // Measure motion about this particle's incoming velocity so a common
    // translation does not swamp the variance in single precision.
    float2 incoming = _VelocityRead[index];
    float2 drift = 0;
    float energy = 0;
    float mass = 0;
    int2 origin = GetCell(p.position);
    [loop] for (int y = -1; y <= 1; y++) [loop] for (int x = -1; x <= 1; x++)
    {
        int2 cell = origin + int2(x, y);
        if (!IsCellValid(cell)) continue;
        int j = _GridHeads[GetCellIndex(cell)], guard = 0;
        [loop] while (j >= 0 && guard++ < _ParticleCapacity)
        {
            LiquidParticle other = _Particles[j];
            if (other.active != 0u && other.vesselId == p.vesselId
                && dot(other.position - p.position, other.position - p.position) < _SmoothingRadius * _SmoothingRadius)
            {
                float2 offset = _VelocityRead[j] - incoming;
                drift += offset * other.volumeMl;
                energy += dot(offset, offset) * other.volumeMl;
                mass += other.volumeMl;
            }
            j = _GridNext[j];
        }
    }
    if (mass <= 0) return incoming;
    drift /= mass;
    float2 mean = incoming + drift;
    // Bound pressure-driven motion by the local RMS speed, preserving this
    // particle's own approach. One fast neighbor cannot accelerate the whole group.
    float ownSquare = dot(drift, drift);
    float variance = max(0.0, energy / mass - ownSquare);
    float maximumRelative = sqrt(max(ownSquare, variance));
    float2 relative = requested - mean;
    float speed = length(relative);
    // Unresolved ice-gap oscillations dissipate in the local flow frame. This
    // never damps the common translation of an incoming stream or falling drop.
    maximumRelative *= exp(-_IceContactRelaxationRate * _StreamParticles[index].stepDt);
    return mean + relative * (speed > maximumRelative ? maximumRelative / max(1e-7, speed) : 1.0);
}
