// The library "jolt" of BRUTAL's bindings, for the processors its packages have none for: the functions the engine reaches, over Jolt's own
// sources. Written from the bindings' published declarations (github.com/ahwootech/BRUTAL, Brutal.Jolt), which name the C++ function behind each.
// Docs/Export.md, "Native libraries for phones". A test holds jolt.functions.txt to what the engine calls.
//
// What the bindings expect:
// - an object goes to C# as its address. "Create" gives one that has a reference, or is the caller's to destroy;
// - what can fail gives null, and Jolt_GetLastError the text, for the thread;
// - vectors come and go as 3 floats. A structure with vectors in it that C# owns may lie at any address and has nothing in the fourth lane:
//   it is read and written float by float, never as Jolt's own type;
// - a filter that is null lets everything through.
#include <Jolt/Jolt.h>
#include <Jolt/Core/Factory.h>
#include <Jolt/Core/JobSystemSingleThreaded.h>
#include <Jolt/Core/JobSystemThreadPool.h>
#include <Jolt/Core/LinearCurve.h>
#include <Jolt/Core/TempAllocator.h>
#include <Jolt/RegisterTypes.h>
#include <Jolt/Geometry/IndexedTriangle.h>
#include <Jolt/Geometry/Plane.h>
#include <Jolt/Physics/PhysicsSystem.h>
#include <Jolt/Physics/StateRecorderImpl.h>
#include <Jolt/Physics/Body/BodyCreationSettings.h>
#include <Jolt/Physics/Body/BodyLock.h>
#include <Jolt/Physics/Character/CharacterVirtual.h>
#include <Jolt/Physics/Collision/CastResult.h>
#include <Jolt/Physics/Collision/CollideShape.h>
#include <Jolt/Physics/Collision/CollisionCollectorImpl.h>
#include <Jolt/Physics/Collision/GroupFilterTable.h>
#include <Jolt/Physics/Collision/RayCast.h>
#include <Jolt/Physics/Collision/ShapeCast.h>
#include <Jolt/Physics/Collision/BroadPhase/BroadPhaseLayerInterfaceTable.h>
#include <Jolt/Physics/Collision/BroadPhase/ObjectVsBroadPhaseLayerFilterTable.h>
#include <Jolt/Physics/Collision/ObjectLayerPairFilterTable.h>
#include <Jolt/Physics/Collision/Shape/BoxShape.h>
#include <Jolt/Physics/Collision/Shape/CapsuleShape.h>
#include <Jolt/Physics/Collision/Shape/ConvexHullShape.h>
#include <Jolt/Physics/Collision/Shape/CylinderShape.h>
#include <Jolt/Physics/Collision/Shape/HeightFieldShape.h>
#include <Jolt/Physics/Collision/Shape/MeshShape.h>
#include <Jolt/Physics/Collision/Shape/OffsetCenterOfMassShape.h>
#include <Jolt/Physics/Collision/Shape/RotatedTranslatedShape.h>
#include <Jolt/Physics/Collision/Shape/ScaledShape.h>
#include <Jolt/Physics/Collision/Shape/SphereShape.h>
#include <Jolt/Physics/Collision/Shape/StaticCompoundShape.h>
#include <Jolt/Physics/Constraints/DistanceConstraint.h>
#include <Jolt/Physics/Constraints/FixedConstraint.h>
#include <Jolt/Physics/Constraints/HingeConstraint.h>
#include <Jolt/Physics/Constraints/PointConstraint.h>
#include <Jolt/Physics/Constraints/SixDOFConstraint.h>
#include <Jolt/Physics/Constraints/SliderConstraint.h>
#include <Jolt/Physics/Constraints/SwingTwistConstraint.h>
#include <Jolt/Physics/SoftBody/SoftBodyCreationSettings.h>
#include <Jolt/Physics/SoftBody/SoftBodyMotionProperties.h>
#include <Jolt/Physics/SoftBody/SoftBodySharedSettings.h>
#include <Jolt/Physics/Vehicle/MotorcycleController.h>
#include <Jolt/Physics/Vehicle/TrackedVehicleController.h>
#include <Jolt/Physics/Vehicle/VehicleConstraint.h>
#include <Jolt/Physics/Vehicle/WheeledVehicleController.h>

#include <cstddef>
#include <cstring>
#include <mutex>
#include <string>
#include <type_traits>
#include <vector>

#if defined(_WIN32)
#define EXPORT extern "C" __declspec(dllexport)
#else
#define EXPORT extern "C" __attribute__((visibility("default")))
#endif
#if defined(__clang__)
#pragma clang diagnostic ignored "-Wreturn-type-c-linkage"
#pragma clang diagnostic ignored "-Winvalid-offsetof"
#elif defined(__GNUC__)
#pragma GCC diagnostic ignored "-Winvalid-offsetof"
#endif

using namespace JPH;

#ifdef JPH_DOUBLE_PRECISION
#error The bindings are of a Jolt in single precision
#endif
static_assert(sizeof(ObjectLayer) == 2);

// ---------------------------------------------------------------- values
namespace
{
    // As the bindings' float2 (Pair), float3 (JPH::Float3 is the same), floatQuat and Plane (Quad), float4x4 and AABox.
    struct Pair { float x, y; };
    struct Quad { float x, y, z, w; };
    struct Float4x4 { float m[16]; };
    struct Box { float min[4], max[4]; };
    struct View { const void *data; uint64 count; };

    Vec3 In(const Float3 &v) { return Vec3(v.x, v.y, v.z); }
    Vec3 In(const float *v) { return Vec3(v[0], v[1], v[2]); }
    Quat In(const Quad &q) { return Quat(q.x, q.y, q.z, q.w); }
    Mat44 In(const Float4x4 &m) { return Mat44::sLoadFloat4x4(reinterpret_cast<const JPH::Float4 *>(m.m)); }
    Plane InPlane(const Quad &p) { return Plane(Vec3(p.x, p.y, p.z), p.w); }
    SubShapeID InSubShape(uint32 id) { SubShapeID s; s.SetValue(id); return s; }

    Pair Out(const Vector<2> &v) { return { v[0], v[1] }; }
    Float3 Out(Vec3Arg v) { return Float3(v.GetX(), v.GetY(), v.GetZ()); }
    Quad Out(QuatArg q) { return { q.GetX(), q.GetY(), q.GetZ(), q.GetW() }; }
    Float4x4 Out(Mat44Arg m) { Float4x4 r; m.StoreFloat4x4(reinterpret_cast<JPH::Float4 *>(r.m)); return r; }
    Box Out(const AABox &b) { return { { b.mMin.GetX(), b.mMin.GetY(), b.mMin.GetZ(), 0 }, { b.mMax.GetX(), b.mMax.GetY(), b.mMax.GetZ(), 0 } }; }

    template <class T> auto Hold(T *t, int) -> decltype(t->AddRef(), void()) { t->AddRef(); }
    template <class T> void Hold(T *, long) { }
    /// What "Create" gives: with a reference, where the type counts them.
    template <class T> T *Made(T *t) { Hold(t, 0); return t; }

    template <class T> const T &Or(const T *filter) { static const T all; return filter != nullptr ? *filter : all; }

    template <class To, class From> void Fill(Array<To> &to, const From *from, size_t count) { to.clear(); to.reserve(count); for (size_t i = 0; i < count; i++) to.push_back(from[i]); }

    thread_local std::string sError;
    template <class T, class Settings> T *Try(const Settings &settings)
    {
        ShapeSettings::ShapeResult result;
        Ref<T> shape = new T(settings, result);
        if (result.HasError()) { sError = result.GetError().c_str(); return nullptr; }
        shape->AddRef();
        return shape;
    }
}

// ---------------------------------------------------------------- structures that both sides read: as the bindings lay them out
#define AT(type, field, offset) static_assert(offsetof(type, field) == offset)
static_assert(sizeof(RayCastResult) == 12); AT(RayCastResult, mFraction, 4); AT(RayCastResult, mSubShapeID2, 8);
static_assert(sizeof(CollideShapeResult) == 1120); AT(CollideShapeResult, mPenetrationAxis, 32); AT(CollideShapeResult, mPenetrationDepth, 48); AT(CollideShapeResult, mSubShapeID1, 52); AT(CollideShapeResult, mSubShapeID2, 56); AT(CollideShapeResult, mBodyID2, 60); AT(CollideShapeResult, mShape1Face, 64); AT(CollideShapeResult, mShape2Face, 592);
static_assert(sizeof(ShapeCastResult) == 1136); AT(ShapeCastResult, mFraction, 1120); AT(ShapeCastResult, mIsBackFaceHit, 1124);
static_assert(sizeof(PhysicsSettings) == 88); AT(PhysicsSettings, mBaumgarte, 12); AT(PhysicsSettings, mPenetrationSlop, 20); AT(PhysicsSettings, mInternalEdgeRemovalVertexToleranceSq, 56); AT(PhysicsSettings, mNumVelocitySteps, 60); AT(PhysicsSettings, mNumPositionSteps, 64); AT(PhysicsSettings, mTimeBeforeSleep, 72); AT(PhysicsSettings, mDeterministicSimulation, 80); AT(PhysicsSettings, mAllowSleeping, 85); AT(PhysicsSettings, mCheckActiveEdges, 86);
static_assert(sizeof(IndexedTriangle) == 20); AT(IndexedTriangle, mMaterialIndex, 12); AT(IndexedTriangle, mUserData, 16);
static_assert(sizeof(CharacterContactSettings) == 2);
static_assert(sizeof(CharacterContact) == 128); AT(CharacterContact, mCharacterIDB, 4); AT(CharacterContact, mSubShapeIDB, 8); AT(CharacterContact, mPosition, 16); AT(CharacterContact, mLinearVelocity, 32); AT(CharacterContact, mContactNormal, 48); AT(CharacterContact, mSurfaceNormal, 64); AT(CharacterContact, mDistance, 80); AT(CharacterContact, mFraction, 84); AT(CharacterContact, mMotionTypeB, 88); AT(CharacterContact, mIsSensorB, 89); AT(CharacterContact, mCharacterB, 96); AT(CharacterContact, mUserData, 104); AT(CharacterContact, mMaterial, 112); AT(CharacterContact, mHadCollision, 120); AT(CharacterContact, mCanPushCharacter, 122);
static_assert(sizeof(SoftBodySharedSettings::Vertex) == 28); AT(SoftBodySharedSettings::Vertex, mVelocity, 12); AT(SoftBodySharedSettings::Vertex, mInvMass, 24);
static_assert(sizeof(SoftBodySharedSettings::Face) == 16); AT(SoftBodySharedSettings::Face, mMaterialIndex, 12);
static_assert(sizeof(SoftBodySharedSettings::VertexAttributes) == 20); AT(SoftBodySharedSettings::VertexAttributes, mShearCompliance, 4); AT(SoftBodySharedSettings::VertexAttributes, mBendCompliance, 8); AT(SoftBodySharedSettings::VertexAttributes, mLRAType, 12); AT(SoftBodySharedSettings::VertexAttributes, mLRAMaxDistanceMultiplier, 16);
static_assert(sizeof(SoftBodyVertex) == 80); AT(SoftBodyVertex, mPosition, 16); AT(SoftBodyVertex, mVelocity, 32); AT(SoftBodyVertex, mCollisionPlane, 48); AT(SoftBodyVertex, mCollidingShapeIndex, 64); AT(SoftBodyVertex, mHasContact, 68); AT(SoftBodyVertex, mLargestPenetration, 72); AT(SoftBodyVertex, mInvMass, 76);
static_assert(sizeof(VehicleAntiRollBar) == 12); AT(VehicleAntiRollBar, mRightWheel, 4); AT(VehicleAntiRollBar, mStiffness, 8);
static_assert(sizeof(VehicleDifferentialSettings) == 24); AT(VehicleDifferentialSettings, mDifferentialRatio, 8); AT(VehicleDifferentialSettings, mLeftRightSplit, 12); AT(VehicleDifferentialSettings, mLimitedSlipRatio, 16); AT(VehicleDifferentialSettings, mEngineTorqueRatio, 20);

// ---------------------------------------------------------------- the library
EXPORT void Jolt_RegisterDefaultAllocator() { RegisterDefaultAllocator(); }
EXPORT void Jolt_RegisterTypes() { RegisterTypes(); }
EXPORT void Jolt_UnregisterTypes() { UnregisterTypes(); }
EXPORT const char *Jolt_GetLastError() { return sError.c_str(); }
EXPORT Factory *Factory_GetInstance() { return Factory::sInstance; }
EXPORT void Factory_SetInstance(Factory *value) { Factory::sInstance = value; }

// ---------------------------------------------------------------- shapes
EXPORT Shape *ShapeSettings_CreateShape(ShapeSettings *self)
{
    ShapeSettings::ShapeResult result = self->Create();
    if (result.HasError()) { sError = result.GetError().c_str(); return nullptr; }
    return Made(result.Get().GetPtr());
}
EXPORT HeightFieldShape *HeightFieldShape_Create_2(const HeightFieldShapeSettings *settings) { return Try<HeightFieldShape>(*settings); }
EXPORT MeshShape *MeshShape_Create_2(const MeshShapeSettings *settings) { return Try<MeshShape>(*settings); }
EXPORT ConvexHullShapeSettings *ConvexHullShapeSettings_Create(const Float3 *points, size_t pointsCount, float convexRadius, const PhysicsMaterial *material)
{
    Array<Vec3> all;
    all.reserve(pointsCount);
    for (size_t i = 0; i < pointsCount; i++) all.push_back(In(points[i]));
    return Made(new ConvexHullShapeSettings(all, convexRadius, material));
}
EXPORT HeightFieldShapeSettings *HeightFieldShapeSettings_Create(const float *samples, Float3 offset, Float3 scale, uint32 sampleCount, const uint8 *materialIndices, const PhysicsMaterial *const *materialList, size_t materialListCount)
{
    PhysicsMaterialList materials;
    Fill(materials, materialList, materialListCount);
    return Made(new HeightFieldShapeSettings(samples, In(offset), In(scale), sampleCount, materialIndices, materials));
}
EXPORT MeshShapeSettings *MeshShapeSettings_Create_3(const Float3 *vertices, size_t verticesCount, const IndexedTriangle *triangles, size_t trianglesCount, const PhysicsMaterial *const *materials, size_t materialsCount)
{
    VertexList corners;
    IndexedTriangleList faces;
    PhysicsMaterialList list;
    Fill(corners, vertices, verticesCount);
    Fill(faces, triangles, trianglesCount);
    Fill(list, materials, materialsCount);
    return Made(new MeshShapeSettings(std::move(corners), std::move(faces), std::move(list)));
}
EXPORT void IndexedTriangle_Create(uint32 i1, uint32 i2, uint32 i3, uint32 materialIndex, uint32 userData, IndexedTriangle *result) { *result = IndexedTriangle(i1, i2, i3, materialIndex, userData); }
EXPORT Quad Plane_Create_3(Float3 normal, float constant) { return { normal.x, normal.y, normal.z, constant }; }

// ---------------------------------------------------------------- bodies
EXPORT Body *Body_GetFixedToWorld() { return &Body::sFixedToWorld; }
EXPORT Shape *BodyInterface_GetShape(BodyInterface *self, uint32 bodyID)
{
    RefConst<Shape> shape = self->GetShape(BodyID(bodyID));
    if (shape != nullptr) shape->AddRef();
    return const_cast<Shape *>(shape.GetPtr());
}
EXPORT BodyLockRead *BodyLockRead_Create(const BodyLockInterface *lockInterface, uint32 bodyID) { return new BodyLockRead(*lockInterface, BodyID(bodyID)); }
EXPORT const Body *BodyLockRead_GetBody(BodyLockRead *self) { return self->Succeeded() ? &self->GetBody() : nullptr; }

EXPORT void SoftBodyMotionProperties_GetVertices(SoftBodyMotionProperties *self, View *result) { *result = { self->GetVertices().data(), self->GetVertices().size() }; }
EXPORT void SoftBodySharedSettings_SetVertices(SoftBodySharedSettings *self, const SoftBodySharedSettings::Vertex *value, size_t valueCount) { Fill(self->mVertices, value, valueCount); }
EXPORT void SoftBodySharedSettings_CreateConstraints(SoftBodySharedSettings *self, const SoftBodySharedSettings::VertexAttributes *vertexAttributes, uint32 vertexAttributesLength, SoftBodySharedSettings::EBendType bendType, float angleTolerance)
{
    self->CreateConstraints(vertexAttributes, vertexAttributesLength, bendType, angleTolerance);
}

// ---------------------------------------------------------------- what C# answers: an object of Jolt's class with a function of C# for each virtual one
#define PROXY(type, proxy) \
    EXPORT proxy *type##_CreateProxy(void *userData) { proxy *p = new proxy; p->user = userData; return p; } \
    EXPORT void type##_DestroyProxy(proxy *self) { delete self; } \
    EXPORT type *type##_ProxyGetBase(proxy *self) { return self; }
#define CALLBACK(function, proxy, field) EXPORT void function(proxy *self, decltype(proxy::field) callback) { self->field = callback; }

namespace
{
    struct BodyFilterProxy final : BodyFilter
    {
        void *user = nullptr;
        bool (*collide)(uint32, void *) = nullptr;
        bool (*collideLocked)(const Body *, void *) = nullptr;
        bool ShouldCollide(const BodyID &inBodyID) const override { return collide == nullptr || collide(inBodyID.GetIndexAndSequenceNumber(), user); }
        bool ShouldCollideLocked(const Body &inBody) const override { return collideLocked == nullptr || collideLocked(&inBody, user); }
    };
    struct ObjectLayerFilterProxy final : ObjectLayerFilter
    {
        void *user = nullptr;
        bool (*collide)(ObjectLayer, void *) = nullptr;
        bool ShouldCollide(ObjectLayer inLayer) const override { return collide == nullptr || collide(inLayer, user); }
    };
    struct CharacterContactListenerProxy final : CharacterContactListener
    {
        using Character = CharacterVirtual;
        using Contact = CharacterContact;
        using Settings = CharacterContactSettings;
        void *user = nullptr;
        void (*adjust)(const Character *, const Body *, Float3 *, Float3 *, void *) = nullptr;
        bool (*validate)(const Character *, const Contact *, void *) = nullptr;
        void (*added)(const Character *, const Contact *, Settings *, void *) = nullptr;
        void (*persisted)(const Character *, const Contact *, Settings *, void *) = nullptr;
        void (*removed)(const Character *, uint32, uint32, void *) = nullptr;
        void (*solve)(const Character *, uint32, uint32, Float3, Float3, Float3, const PhysicsMaterial *, Float3, Float3 *, void *) = nullptr;
        bool (*characterValidate)(const Character *, const Contact *, void *) = nullptr;
        void (*characterAdded)(const Character *, const Contact *, Settings *, void *) = nullptr;
        void (*characterPersisted)(const Character *, const Contact *, Settings *, void *) = nullptr;
        void (*characterRemoved)(const Character *, uint32, uint32, void *) = nullptr;
        void (*characterSolve)(const Character *, const Character *, uint32, Float3, Float3, Float3, const PhysicsMaterial *, Float3, Float3 *, void *) = nullptr;

        void OnAdjustBodyVelocity(const Character *inCharacter, const Body &inBody2, Vec3 &ioLinearVelocity, Vec3 &ioAngularVelocity) override
        {
            if (adjust == nullptr) return;
            Float3 linear = Out(ioLinearVelocity), angular = Out(ioAngularVelocity);
            adjust(inCharacter, &inBody2, &linear, &angular, user);
            ioLinearVelocity = In(linear);
            ioAngularVelocity = In(angular);
        }
        bool OnContactValidate(const Character *inCharacter, const Contact &inContact) override { return validate == nullptr || validate(inCharacter, &inContact, user); }
        void OnContactAdded(const Character *inCharacter, const Contact &inContact, Settings &ioSettings) override { if (added != nullptr) added(inCharacter, &inContact, &ioSettings, user); }
        void OnContactPersisted(const Character *inCharacter, const Contact &inContact, Settings &ioSettings) override { if (persisted != nullptr) persisted(inCharacter, &inContact, &ioSettings, user); }
        void OnContactRemoved(const Character *inCharacter, const BodyID &inBodyID2, const SubShapeID &inSubShapeID2) override { if (removed != nullptr) removed(inCharacter, inBodyID2.GetIndexAndSequenceNumber(), inSubShapeID2.GetValue(), user); }
        void OnContactSolve(const Character *inCharacter, const BodyID &inBodyID2, const SubShapeID &inSubShapeID2, RVec3Arg inContactPosition, Vec3Arg inContactNormal, Vec3Arg inContactVelocity, const PhysicsMaterial *inContactMaterial, Vec3Arg inCharacterVelocity, Vec3 &ioNewCharacterVelocity) override
        {
            if (solve == nullptr) return;
            Float3 velocity = Out(ioNewCharacterVelocity);
            solve(inCharacter, inBodyID2.GetIndexAndSequenceNumber(), inSubShapeID2.GetValue(), Out(inContactPosition), Out(inContactNormal), Out(inContactVelocity), inContactMaterial, Out(inCharacterVelocity), &velocity, user);
            ioNewCharacterVelocity = In(velocity);
        }
        bool OnCharacterContactValidate(const Character *inCharacter, const Contact &inContact) override { return characterValidate == nullptr || characterValidate(inCharacter, &inContact, user); }
        void OnCharacterContactAdded(const Character *inCharacter, const Contact &inContact, Settings &ioSettings) override { if (characterAdded != nullptr) characterAdded(inCharacter, &inContact, &ioSettings, user); }
        void OnCharacterContactPersisted(const Character *inCharacter, const Contact &inContact, Settings &ioSettings) override { if (characterPersisted != nullptr) characterPersisted(inCharacter, &inContact, &ioSettings, user); }
        void OnCharacterContactRemoved(const Character *inCharacter, const CharacterID &inOtherCharacterID, const SubShapeID &inSubShapeID2) override { if (characterRemoved != nullptr) characterRemoved(inCharacter, inOtherCharacterID.GetValue(), inSubShapeID2.GetValue(), user); }
        void OnCharacterContactSolve(const Character *inCharacter, const Character *inOtherCharacter, const SubShapeID &inSubShapeID2, RVec3Arg inContactPosition, Vec3Arg inContactNormal, Vec3Arg inContactVelocity, const PhysicsMaterial *inContactMaterial, Vec3Arg inCharacterVelocity, Vec3 &ioNewCharacterVelocity) override
        {
            if (characterSolve == nullptr) return;
            Float3 velocity = Out(ioNewCharacterVelocity);
            characterSolve(inCharacter, inOtherCharacter, inSubShapeID2.GetValue(), Out(inContactPosition), Out(inContactNormal), Out(inContactVelocity), inContactMaterial, Out(inCharacterVelocity), &velocity, user);
            ioNewCharacterVelocity = In(velocity);
        }
    };
}

PROXY(BodyFilter, BodyFilterProxy)
CALLBACK(BodyFilter_ProxySetShouldCollide, BodyFilterProxy, collide)
CALLBACK(BodyFilter_ProxySetShouldCollideLocked, BodyFilterProxy, collideLocked)
PROXY(ObjectLayerFilter, ObjectLayerFilterProxy)
CALLBACK(ObjectLayerFilter_ProxySetShouldCollide, ObjectLayerFilterProxy, collide)
PROXY(CharacterContactListener, CharacterContactListenerProxy)
CALLBACK(CharacterContactListener_ProxySetOnAdjustBodyVelocity, CharacterContactListenerProxy, adjust)
CALLBACK(CharacterContactListener_ProxySetOnContactValidate, CharacterContactListenerProxy, validate)
CALLBACK(CharacterContactListener_ProxySetOnContactAdded, CharacterContactListenerProxy, added)
CALLBACK(CharacterContactListener_ProxySetOnContactPersisted, CharacterContactListenerProxy, persisted)
CALLBACK(CharacterContactListener_ProxySetOnContactRemoved, CharacterContactListenerProxy, removed)
CALLBACK(CharacterContactListener_ProxySetOnContactSolve, CharacterContactListenerProxy, solve)
CALLBACK(CharacterContactListener_ProxySetOnCharacterContactValidate, CharacterContactListenerProxy, characterValidate)
CALLBACK(CharacterContactListener_ProxySetOnCharacterContactAdded, CharacterContactListenerProxy, characterAdded)
CALLBACK(CharacterContactListener_ProxySetOnCharacterContactPersisted, CharacterContactListenerProxy, characterPersisted)
CALLBACK(CharacterContactListener_ProxySetOnCharacterContactRemoved, CharacterContactListenerProxy, characterRemoved)
CALLBACK(CharacterContactListener_ProxySetOnCharacterContactSolve, CharacterContactListenerProxy, characterSolve)

// ---------------------------------------------------------------- contacts, kept until C# fetches them after the step
namespace
{
    struct ContactEvent { uint32 kind, body1, body2, subShape1, subShape2; float depth; Float3 normal, point; uint64 user1, user2; };
    static_assert(sizeof(ContactEvent) == 64); AT(ContactEvent, normal, 24); AT(ContactEvent, point, 36); AT(ContactEvent, user1, 48);

    // (Jolt calls it from its worker threads; C# only between the steps)
    class ContactEventListener final : public ContactListener
    {
    public:
        ContactEventListener(uint32 capacity, uint32 mask) : ring(capacity), mask(mask) { }
        void OnContactAdded(const Body &inBody1, const Body &inBody2, const ContactManifold &inManifold, ContactSettings &) override { Touch(0, inBody1, inBody2, inManifold); }
        void OnContactPersisted(const Body &inBody1, const Body &inBody2, const ContactManifold &inManifold, ContactSettings &) override { Touch(1, inBody1, inBody2, inManifold); }
        void OnContactRemoved(const SubShapeIDPair &inPair) override
        {
            if (!(mask & 4)) return;
            ContactEvent e { };
            e.kind = 2;
            e.body1 = inPair.GetBody1ID().GetIndexAndSequenceNumber();
            e.body2 = inPair.GetBody2ID().GetIndexAndSequenceNumber();
            e.subShape1 = inPair.GetSubShapeID1().GetValue();
            e.subShape2 = inPair.GetSubShapeID2().GetValue();
            Add(e);
        }
        uint32 Drain(ContactEvent *to, uint32 room, uint32 *remaining)
        {
            std::lock_guard<std::mutex> lock(gate);
            uint32 n = std::min(room, count);
            for (uint32 i = 0; i < n; i++) to[i] = ring[(first + i) % ring.size()];
            first = n == count ? 0 : uint32((first + n) % ring.size());
            count -= n;
            if (remaining != nullptr) *remaining = count;
            return n;
        }
        void Clear() { std::lock_guard<std::mutex> lock(gate); first = count = 0; }
        uint32 Pending() { std::lock_guard<std::mutex> lock(gate); return count; }
        uint32 Dropped() { std::lock_guard<std::mutex> lock(gate); return dropped; }
        uint32 Capacity() const { return uint32(ring.size()); }

    private:
        void Touch(uint32 kind, const Body &body1, const Body &body2, const ContactManifold &manifold)
        {
            if (!(mask & (1u << kind))) return;
            ContactEvent e { };
            e.kind = kind;
            e.body1 = body1.GetID().GetIndexAndSequenceNumber();
            e.body2 = body2.GetID().GetIndexAndSequenceNumber();
            e.subShape1 = manifold.mSubShapeID1.GetValue();
            e.subShape2 = manifold.mSubShapeID2.GetValue();
            e.depth = manifold.mPenetrationDepth;
            e.normal = Out(manifold.mWorldSpaceNormal);
            if (!manifold.mRelativeContactPointsOn1.empty()) e.point = Out(manifold.GetWorldSpaceContactPointOn1(0));
            e.user1 = body1.GetUserData();
            e.user2 = body2.GetUserData();
            Add(e);
        }
        void Add(const ContactEvent &e)
        {
            std::lock_guard<std::mutex> lock(gate);
            if (count == ring.size()) dropped++; else ring[(first + count++) % ring.size()] = e;
        }

        std::mutex gate;
        std::vector<ContactEvent> ring;
        uint32 mask, first = 0, count = 0, dropped = 0;
    };
}

EXPORT ContactEventListener *Jolt_ContactEventListenerCreate(uint32 capacity, uint32 mask) { return new ContactEventListener(capacity, mask); }
EXPORT void Jolt_ContactEventListenerDestroy(ContactEventListener *listener) { delete listener; }
EXPORT ContactListener *Jolt_ContactEventListenerGetBase(ContactEventListener *listener) { return listener; }
EXPORT uint32 Jolt_ContactEventListenerDrain(ContactEventListener *listener, ContactEvent *events, uint32 capacity, uint32 *remaining) { return listener->Drain(events, capacity, remaining); }
EXPORT void Jolt_ContactEventListenerClear(ContactEventListener *listener) { listener->Clear(); }
EXPORT uint32 Jolt_ContactEventListenerGetPending(ContactEventListener *listener) { return listener->Pending(); }
EXPORT uint32 Jolt_ContactEventListenerGetDropped(ContactEventListener *listener) { return listener->Dropped(); }
EXPORT uint32 Jolt_ContactEventListenerGetCapacity(ContactEventListener *listener) { return listener->Capacity(); }

// ---------------------------------------------------------------- queries
namespace
{
    struct RayIn { float origin[4], direction[4]; };
    struct ShapeCastIn { const Shape *shape; void *pad; float scale[4]; Float4x4 start; float direction[4]; Box bounds; };
    static_assert(sizeof(ShapeCastIn) == 144); AT(ShapeCastIn, start, 32); AT(ShapeCastIn, direction, 96);

    RRayCast Get(const RayIn &ray) { return RRayCast(In(ray.origin), In(ray.direction)); }
    RShapeCast Get(const ShapeCastIn &cast) { return RShapeCast(cast.shape, In(cast.scale), In(cast.start), In(cast.direction)); }

    /// All hits: as many as there is room for go to C#, and all are counted.
    template <class Collector> struct Every final : Collector
    {
        using Result = typename Collector::ResultType;
        void *to; uint32 room, count = 0;
        Every(void *to, uint32 room) : to(to), room(room) { }
        void AddHit(const Result &hit) override { if (count < room) memcpy(static_cast<uint8 *>(to) + size_t(count) * sizeof(Result), &hit, sizeof(Result)); count++; }
    };
    /// The nearest hit, or a result as Jolt makes an empty one.
    template <class Collector, class Query> uint32 Nearest(void *to, Query &&query)
    {
        ClosestHitCollisionCollector<Collector> collector;
        query(collector);
        memcpy(to, &collector.mHit, sizeof(collector.mHit));
        return collector.HadHit() ? 1 : 0;
    }
}

#define FILTERS const BroadPhaseLayerFilter *broadPhaseLayerFilter, const ObjectLayerFilter *objectLayerFilter, const BodyFilter *bodyFilter, const ShapeFilter *shapeFilter
#define THE_FILTERS Or(broadPhaseLayerFilter), Or(objectLayerFilter), Or(bodyFilter), Or(shapeFilter)

EXPORT uint32 NarrowPhaseQuery_CastRay_2(NarrowPhaseQuery *self, const RayIn *ray, const RayCastSettings *settings, void *buffer, uint32 capacity, FILTERS)
{
    Every<CastRayCollector> hits(buffer, capacity);
    self->CastRay(Get(*ray), *settings, hits, THE_FILTERS);
    return hits.count;
}
EXPORT uint32 NarrowPhaseQuery_CastRayClosest(NarrowPhaseQuery *self, const RayIn *ray, const RayCastSettings *settings, void *result, FILTERS)
{
    return Nearest<CastRayCollector>(result, [&](CastRayCollector &hits) { self->CastRay(Get(*ray), *settings, hits, THE_FILTERS); });
}
EXPORT uint32 NarrowPhaseQuery_CastShape(NarrowPhaseQuery *self, const ShapeCastIn *shapeCast, const ShapeCastSettings *settings, Float3 baseOffset, void *buffer, uint32 capacity, FILTERS)
{
    Every<CastShapeCollector> hits(buffer, capacity);
    self->CastShape(Get(*shapeCast), *settings, In(baseOffset), hits, THE_FILTERS);
    return hits.count;
}
EXPORT uint32 NarrowPhaseQuery_CastShapeClosest(NarrowPhaseQuery *self, const ShapeCastIn *shapeCast, const ShapeCastSettings *settings, Float3 baseOffset, void *result, FILTERS)
{
    return Nearest<CastShapeCollector>(result, [&](CastShapeCollector &hits) { self->CastShape(Get(*shapeCast), *settings, In(baseOffset), hits, THE_FILTERS); });
}
EXPORT uint32 NarrowPhaseQuery_CollideShape(NarrowPhaseQuery *self, const Shape *shape, Float3 shapeScale, const Float4x4 *centerOfMassTransform, const CollideShapeSettings *settings, Float3 baseOffset, void *buffer, uint32 capacity, FILTERS)
{
    Every<CollideShapeCollector> hits(buffer, capacity);
    self->CollideShape(shape, In(shapeScale), In(*centerOfMassTransform), *settings, In(baseOffset), hits, THE_FILTERS);
    return hits.count;
}
EXPORT uint32 NarrowPhaseQuery_CollideShapeClosest(NarrowPhaseQuery *self, const Shape *shape, Float3 shapeScale, const Float4x4 *centerOfMassTransform, const CollideShapeSettings *settings, Float3 baseOffset, void *result, FILTERS)
{
    return Nearest<CollideShapeCollector>(result, [&](CollideShapeCollector &hits) { self->CollideShape(shape, In(shapeScale), In(*centerOfMassTransform), *settings, In(baseOffset), hits, THE_FILTERS); });
}

namespace
{
    // A CollideShapeResult for C#, which may put it at any address.
    struct ResultOut { uint32 word[sizeof(CollideShapeResult) / 4]; };
}
EXPORT ResultOut CollideShapeResult_Create()
{
    // (Jolt's constructor leaves the points open; here they are 0, and the faces empty)
    ResultOut r = {};
    r.word[offsetof(CollideShapeResult, mSubShapeID1) / 4] = SubShapeID().GetValue();
    r.word[offsetof(CollideShapeResult, mSubShapeID2) / 4] = SubShapeID().GetValue();
    r.word[offsetof(CollideShapeResult, mBodyID2) / 4] = BodyID().GetIndexAndSequenceNumber();
    return r;
}
EXPORT uint32 PhysicsSystem_DefaultSimCollideBodyVsBodyClosest(const Body *body1, const Body *body2, const Float4x4 *centerOfMassTransform1, const Float4x4 *centerOfMassTransform2, CollideShapeSettings *settings, void *result, const ShapeFilter *shapeFilter)
{
    return Nearest<CollideShapeCollector>(result, [&](CollideShapeCollector &hits) { PhysicsSystem::sDefaultSimCollideBodyVsBody(*body1, *body2, In(*centerOfMassTransform1), In(*centerOfMassTransform2), *settings, hits, Or(shapeFilter)); });
}

// ---------------------------------------------------------------- saved states
/// The size of all of it, however much fits. The recorder stays as it is, its place for reading too.
EXPORT size_t StateRecorderImpl_GetDataBytes(StateRecorderImpl *self, uint8 *buffer, size_t bufferCount)
{
    std::string data = self->GetData();
    size_t count = data.size() < bufferCount ? data.size() : bufferCount;
    if (count > 0) std::memcpy(buffer, data.data(), count);
    return data.size();
}

// ---------------------------------------------------------------- characters
namespace
{
    struct ExtendedUpdateIn { float down[4], up[4], minForward, forwardTest, cosForward, pad, downExtra[4]; };
    static_assert(sizeof(ExtendedUpdateIn) == 64);
}
EXPORT void CharacterVirtual_ExtendedUpdate(CharacterVirtual *self, float deltaTime, Float3 gravity, const ExtendedUpdateIn *settings, FILTERS, TempAllocator *allocator)
{
    CharacterVirtual::ExtendedUpdateSettings s;
    s.mStickToFloorStepDown = In(settings->down);
    s.mWalkStairsStepUp = In(settings->up);
    s.mWalkStairsMinStepForward = settings->minForward;
    s.mWalkStairsStepForwardTest = settings->forwardTest;
    s.mWalkStairsCosAngleForwardContact = settings->cosForward;
    s.mWalkStairsStepDownExtra = In(settings->downExtra);
    self->ExtendedUpdate(deltaTime, In(gravity), s, THE_FILTERS, *allocator);
}
EXPORT void CharacterVirtual_GetActiveContacts(CharacterVirtual *self, View *result) { *result = { self->GetActiveContacts().data(), self->GetActiveContacts().size() }; }

// ---------------------------------------------------------------- constraints
EXPORT TwoBodyConstraint *TwoBodyConstraintSettings_Create(TwoBodyConstraintSettings *self, Body *body1, Body *body2) { return Made(self->Create(*body1, *body2)); }

#define AS(function, type, kind) EXPORT type *function(Constraint *self) { return self != nullptr && self->GetSubType() == EConstraintSubType::kind ? static_cast<type *>(self) : nullptr; }
AS(Constraint_AsDistanceConstraint, DistanceConstraint, Distance)
AS(Constraint_AsFixedConstraint, FixedConstraint, Fixed)
AS(Constraint_AsHingeConstraint, HingeConstraint, Hinge)
AS(Constraint_AsPointConstraint, PointConstraint, Point)
AS(Constraint_AsSixDOFConstraint, SixDOFConstraint, SixDOF)
AS(Constraint_AsSliderConstraint, SliderConstraint, Slider)
AS(Constraint_AsSwingTwistConstraint, SwingTwistConstraint, SwingTwist)

// ---------------------------------------------------------------- vehicles
EXPORT PhysicsStepListener *VehicleConstraint_AsPhysicsStepListener(VehicleConstraint *self) { return self; }
// (Jolt keeps no kind for these; the build turns C++'s own on)
EXPORT MotorcycleController *VehicleController_AsMotorcycleController(VehicleController *self) { return dynamic_cast<MotorcycleController *>(self); }
EXPORT TrackedVehicleController *VehicleController_AsTrackedVehicleController(VehicleController *self) { return dynamic_cast<TrackedVehicleController *>(self); }
EXPORT WheeledVehicleController *VehicleController_AsWheeledVehicleController(VehicleController *self) { return dynamic_cast<WheeledVehicleController *>(self); }
EXPORT Wheel *VehicleConstraint_GetWheel(VehicleConstraint *self, uint32 idx, uint32 *inRange) { *inRange = idx < self->GetWheels().size(); return *inRange ? self->GetWheel(idx) : nullptr; }
EXPORT void VehicleConstraintSettings_SetAntiRollBars(VehicleConstraintSettings *self, const VehicleAntiRollBar *value, size_t valueCount) { Fill(self->mAntiRollBars, value, valueCount); }
EXPORT void VehicleConstraintSettings_SetWheels(VehicleConstraintSettings *self, WheelSettings *const *value, size_t valueCount) { Fill(self->mWheels, value, valueCount); }
EXPORT VehicleTrackSettings *TrackedVehicleControllerSettings_GetTracks(TrackedVehicleControllerSettings *self, uint32 index) { return &self->mTracks[index]; }
EXPORT void VehicleTrackSettings_SetWheels(VehicleTrackSettings *self, const uint32 *value, size_t valueCount) { Fill(self->mWheels, value, valueCount); }
EXPORT void VehicleTransmissionSettings_GetGearRatios(VehicleTransmissionSettings *self, View *result) { *result = { self->mGearRatios.data(), self->mGearRatios.size() }; }
EXPORT void VehicleTransmissionSettings_SetGearRatios(VehicleTransmissionSettings *self, const float *value, size_t valueCount) { Fill(self->mGearRatios, value, valueCount); }
EXPORT void VehicleTransmissionSettings_SetReverseGearRatios(VehicleTransmissionSettings *self, const float *value, size_t valueCount) { Fill(self->mReverseGearRatios, value, valueCount); }
EXPORT void WheeledVehicleControllerSettings_SetDifferentials(WheeledVehicleControllerSettings *self, const VehicleDifferentialSettings *value, size_t valueCount) { Fill(self->mDifferentials, value, valueCount); }

// ---------------------------------------------------------------- the rest: one call or one field each
#include "jolt.plain.inc"
