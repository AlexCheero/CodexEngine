// The functions of jolt.cpp that are one call or one field of Jolt.
// The sizes of the enumerations as the bindings have them.
static_assert(sizeof(CharacterBase::EGroundState) == 4);
static_assert(sizeof(EActivation) == 4);
static_assert(sizeof(EAllowedDOFs) == 1);
static_assert(sizeof(EBackFaceMode) == 1);
static_assert(sizeof(EConstraintSpace) == 4);
static_assert(sizeof(EConstraintSubType) == 4);
static_assert(sizeof(EMotionQuality) == 1);
static_assert(sizeof(EMotionType) == 1);
static_assert(sizeof(EMotorState) == 4);
static_assert(sizeof(EOverrideMassProperties) == 1);
static_assert(sizeof(EPhysicsUpdateError) == 4);
static_assert(sizeof(ESpringMode) == 1);
static_assert(sizeof(ESwingType) == 1);
static_assert(sizeof(ETransmissionMode) == 1);
static_assert(sizeof(SixDOFConstraintSettings::EAxis) == 4);

// Body
EXPORT bool Body_ApplyBuoyancyImpulse_2(Body *self, float totalVolume, float submergedVolume, Float3 relativeCenterOfBuoyancy, float buoyancy, float linearDrag, float angularDrag, Float3 fluidVelocity, Float3 gravity, float deltaTime) { return self->ApplyBuoyancyImpulse(totalVolume, submergedVolume, In(relativeCenterOfBuoyancy), buoyancy, linearDrag, angularDrag, In(fluidVelocity), In(gravity), deltaTime); }
EXPORT Float4x4 Body_GetCenterOfMassTransform(Body *self) { return Out(self->GetCenterOfMassTransform()); }
EXPORT MotionProperties *Body_GetMotionPropertiesUnchecked(Body *self) { return const_cast<MotionProperties *>(self->GetMotionPropertiesUnchecked()); }
EXPORT Quad Body_GetRotation(Body *self) { return Out(self->GetRotation()); }
EXPORT void Body_GetSubmergedVolume(Body *self, Float3 surfacePosition, Float3 surfaceNormal, float *totalVolume, float *submergedVolume, Float3 *relativeCenterOfBuoyancy) { Vec3 relativeCenterOfBuoyancyOf; self->GetSubmergedVolume(In(surfacePosition), In(surfaceNormal), *totalVolume, *submergedVolume, relativeCenterOfBuoyancyOf); *relativeCenterOfBuoyancy = Out(relativeCenterOfBuoyancyOf); }
EXPORT Float3 Body_GetWorldSpaceSurfaceNormal(Body *self, uint32 subShapeID, Float3 position) { return Out(self->GetWorldSpaceSurfaceNormal(InSubShape(subShapeID), In(position))); }
EXPORT bool Body_IsDynamic(Body *self) { return self->IsDynamic(); }

// BodyCreationSettings
EXPORT BodyCreationSettings *BodyCreationSettings_Create_3(const Shape *shape, Float3 position, Quad rotation, EMotionType motionType, uint16 objectLayer) { return Made(new BodyCreationSettings(shape, In(position), In(rotation), motionType, objectLayer)); }
EXPORT void BodyCreationSettings_Destroy(BodyCreationSettings *self) { delete self; }
EXPORT void BodyCreationSettings_SetAllowedDOFs(BodyCreationSettings *self, EAllowedDOFs value) { self->mAllowedDOFs = value; }
EXPORT void BodyCreationSettings_SetAngularDamping(BodyCreationSettings *self, float value) { self->mAngularDamping = value; }
EXPORT void BodyCreationSettings_SetCollisionGroup(BodyCreationSettings *self, CollisionGroup *value) { self->mCollisionGroup = *value; }
EXPORT void BodyCreationSettings_SetFriction(BodyCreationSettings *self, float value) { self->mFriction = value; }
EXPORT void BodyCreationSettings_SetGravityFactor(BodyCreationSettings *self, float value) { self->mGravityFactor = value; }
EXPORT void BodyCreationSettings_SetIsSensor(BodyCreationSettings *self, bool value) { self->mIsSensor = value; }
EXPORT void BodyCreationSettings_SetLinearDamping(BodyCreationSettings *self, float value) { self->mLinearDamping = value; }
EXPORT void BodyCreationSettings_SetMassPropertiesOverride(BodyCreationSettings *self, MassProperties *value) { self->mMassPropertiesOverride = *value; }
EXPORT void BodyCreationSettings_SetOverrideMassProperties(BodyCreationSettings *self, EOverrideMassProperties value) { self->mOverrideMassProperties = value; }

// BodyFilter
EXPORT BodyFilter *BodyFilter_Create() { return Made(new BodyFilter); }
EXPORT void BodyFilter_Destroy(BodyFilter *self) { delete self; }

// BodyInterface
EXPORT void BodyInterface_ActivateBody(BodyInterface *self, uint32 bodyID) { self->ActivateBody(BodyID(bodyID)); }
EXPORT void BodyInterface_AddAngularImpulse(BodyInterface *self, uint32 bodyID, Float3 angularImpulse) { self->AddAngularImpulse(BodyID(bodyID), In(angularImpulse)); }
EXPORT void BodyInterface_AddBody(BodyInterface *self, uint32 bodyID, EActivation activationMode) { self->AddBody(BodyID(bodyID), activationMode); }
EXPORT void BodyInterface_AddImpulse(BodyInterface *self, uint32 bodyID, Float3 impulse) { self->AddImpulse(BodyID(bodyID), In(impulse)); }
EXPORT void BodyInterface_AddImpulse_2(BodyInterface *self, uint32 bodyID, Float3 impulse, Float3 point) { self->AddImpulse(BodyID(bodyID), In(impulse), In(point)); }
EXPORT uint32 BodyInterface_CreateAndAddBody(BodyInterface *self, const BodyCreationSettings *settings, EActivation activationMode) { return self->CreateAndAddBody(*settings, activationMode).GetIndexAndSequenceNumber(); }
EXPORT uint32 BodyInterface_CreateAndAddSoftBody(BodyInterface *self, const SoftBodyCreationSettings *settings, EActivation activationMode) { return self->CreateAndAddSoftBody(*settings, activationMode).GetIndexAndSequenceNumber(); }
EXPORT void BodyInterface_DestroyBody(BodyInterface *self, uint32 bodyID) { self->DestroyBody(BodyID(bodyID)); }
EXPORT Float3 BodyInterface_GetAngularVelocity(BodyInterface *self, uint32 bodyID) { return Out(self->GetAngularVelocity(BodyID(bodyID))); }
EXPORT Float3 BodyInterface_GetCenterOfMassPosition(BodyInterface *self, uint32 bodyID) { return Out(self->GetCenterOfMassPosition(BodyID(bodyID))); }
EXPORT Float4x4 BodyInterface_GetCenterOfMassTransform(BodyInterface *self, uint32 bodyID) { return Out(self->GetCenterOfMassTransform(BodyID(bodyID))); }
EXPORT Float3 BodyInterface_GetLinearVelocity(BodyInterface *self, uint32 bodyID) { return Out(self->GetLinearVelocity(BodyID(bodyID))); }
EXPORT Float3 BodyInterface_GetPointVelocity(BodyInterface *self, uint32 bodyID, Float3 point) { return Out(self->GetPointVelocity(BodyID(bodyID), In(point))); }
EXPORT void BodyInterface_GetPositionAndRotation(BodyInterface *self, uint32 bodyID, Float3 *position, Quad *rotation) { Vec3 positionOf; Quat rotationOf; self->GetPositionAndRotation(BodyID(bodyID), positionOf, rotationOf); *position = Out(positionOf); *rotation = Out(rotationOf); }
EXPORT Quad BodyInterface_GetRotation(BodyInterface *self, uint32 bodyID) { return Out(self->GetRotation(BodyID(bodyID))); }
EXPORT bool BodyInterface_IsActive(BodyInterface *self, uint32 bodyID) { return self->IsActive(BodyID(bodyID)); }
EXPORT bool BodyInterface_IsAdded(BodyInterface *self, uint32 bodyID) { return self->IsAdded(BodyID(bodyID)); }
EXPORT void BodyInterface_MoveKinematic(BodyInterface *self, uint32 bodyID, Float3 targetPosition, Quad targetRotation, float deltaTime) { self->MoveKinematic(BodyID(bodyID), In(targetPosition), In(targetRotation), deltaTime); }
EXPORT void BodyInterface_RemoveBody(BodyInterface *self, uint32 bodyID) { self->RemoveBody(BodyID(bodyID)); }
EXPORT void BodyInterface_SetAngularVelocity(BodyInterface *self, uint32 bodyID, Float3 angularVelocity) { self->SetAngularVelocity(BodyID(bodyID), In(angularVelocity)); }
EXPORT void BodyInterface_SetCollisionGroup(BodyInterface *self, uint32 bodyID, const CollisionGroup *collisionGroup) { self->SetCollisionGroup(BodyID(bodyID), *collisionGroup); }
EXPORT void BodyInterface_SetFriction(BodyInterface *self, uint32 bodyID, float friction) { self->SetFriction(BodyID(bodyID), friction); }
EXPORT void BodyInterface_SetGravityFactor(BodyInterface *self, uint32 bodyID, float gravityFactor) { self->SetGravityFactor(BodyID(bodyID), gravityFactor); }
EXPORT void BodyInterface_SetLinearVelocity(BodyInterface *self, uint32 bodyID, Float3 linearVelocity) { self->SetLinearVelocity(BodyID(bodyID), In(linearVelocity)); }
EXPORT void BodyInterface_SetMotionQuality(BodyInterface *self, uint32 bodyID, EMotionQuality motionQuality) { self->SetMotionQuality(BodyID(bodyID), motionQuality); }
EXPORT void BodyInterface_SetMotionType(BodyInterface *self, uint32 bodyID, EMotionType motionType, EActivation activationMode) { self->SetMotionType(BodyID(bodyID), motionType, activationMode); }
EXPORT void BodyInterface_SetPositionAndRotationWhenChanged(BodyInterface *self, uint32 bodyID, Float3 position, Quad rotation, EActivation activationMode) { self->SetPositionAndRotationWhenChanged(BodyID(bodyID), In(position), In(rotation), activationMode); }
EXPORT void BodyInterface_SetPositionRotationAndVelocity(BodyInterface *self, uint32 bodyID, Float3 position, Quad rotation, Float3 linearVelocity, Float3 angularVelocity) { self->SetPositionRotationAndVelocity(BodyID(bodyID), In(position), In(rotation), In(linearVelocity), In(angularVelocity)); }
EXPORT void BodyInterface_SetShape(BodyInterface *self, uint32 bodyID, const Shape *shape, bool updateMassProperties, EActivation activationMode) { self->SetShape(BodyID(bodyID), shape, updateMassProperties, activationMode); }

// BodyLockInterface
EXPORT Body *BodyLockInterface_TryGetBody(BodyLockInterface *self, uint32 bodyID) { return self->TryGetBody(BodyID(bodyID)); }

// BodyLockRead
EXPORT void BodyLockRead_Destroy(BodyLockRead *self) { delete self; }

// BoxShape
EXPORT BoxShape *BoxShape_Create_3(Float3 halfExtent, float convexRadius, const PhysicsMaterial *material) { return Made(new BoxShape(In(halfExtent), convexRadius, material)); }

// BroadPhaseLayerFilter
EXPORT BroadPhaseLayerFilter *BroadPhaseLayerFilter_Create() { return Made(new BroadPhaseLayerFilter); }
EXPORT void BroadPhaseLayerFilter_Destroy(BroadPhaseLayerFilter *self) { delete self; }

// BroadPhaseLayerInterfaceTable
EXPORT BroadPhaseLayerInterfaceTable *BroadPhaseLayerInterfaceTable_Create(uint32 numObjectLayers, uint32 numBroadPhaseLayers) { return Made(new BroadPhaseLayerInterfaceTable(numObjectLayers, numBroadPhaseLayers)); }
EXPORT void BroadPhaseLayerInterfaceTable_Destroy(BroadPhaseLayerInterfaceTable *self) { delete self; }
EXPORT void BroadPhaseLayerInterfaceTable_MapObjectToBroadPhaseLayer(BroadPhaseLayerInterfaceTable *self, uint16 objectLayer, uint8 broadPhaseLayer) { self->MapObjectToBroadPhaseLayer(objectLayer, BroadPhaseLayer(broadPhaseLayer)); }

// CapsuleShape
EXPORT CapsuleShape *CapsuleShape_Create_3(float halfHeightOfCylinder, float radius, const PhysicsMaterial *material) { return Made(new CapsuleShape(halfHeightOfCylinder, radius, material)); }

// CharacterBase
EXPORT CharacterBase::EGroundState CharacterBase_GetGroundState(CharacterBase *self) { return self->GetGroundState(); }
EXPORT bool CharacterBase_IsSlopeTooSteep(CharacterBase *self, Float3 normal) { return self->IsSlopeTooSteep(In(normal)); }
EXPORT void CharacterBase_Release(CharacterBase *self) { self->Release(); }

// CharacterBaseSettings
EXPORT void CharacterBaseSettings_Release(CharacterBaseSettings *self) { self->Release(); }
EXPORT void CharacterBaseSettings_SetMaxSlopeAngle(CharacterBaseSettings *self, float value) { self->mMaxSlopeAngle = value; }
EXPORT void CharacterBaseSettings_SetShape(CharacterBaseSettings *self, Shape *value) { self->mShape = value; }
EXPORT void CharacterBaseSettings_SetSupportingVolume(CharacterBaseSettings *self, Quad value) { self->mSupportingVolume = InPlane(value); }

// CharacterVirtual
EXPORT CharacterVirtual *CharacterVirtual_Create_2(const CharacterVirtualSettings *settings, Float3 position, Quad rotation, PhysicsSystem *system) { return Made(new CharacterVirtual(settings, In(position), In(rotation), system)); }
EXPORT uint32 CharacterVirtual_GetInnerBodyID(CharacterVirtual *self) { return self->GetInnerBodyID().GetIndexAndSequenceNumber(); }
EXPORT Float3 CharacterVirtual_GetPosition(CharacterVirtual *self) { return Out(self->GetPosition()); }
EXPORT void CharacterVirtual_RefreshContacts(CharacterVirtual *self, const BroadPhaseLayerFilter *broadPhaseLayerFilter, const ObjectLayerFilter *objectLayerFilter, const BodyFilter *bodyFilter, const ShapeFilter *shapeFilter, TempAllocator *allocator) { self->RefreshContacts(Or(broadPhaseLayerFilter), Or(objectLayerFilter), Or(bodyFilter), Or(shapeFilter), *allocator); }
EXPORT void CharacterVirtual_SetLinearVelocity(CharacterVirtual *self, Float3 linearVelocity) { self->SetLinearVelocity(In(linearVelocity)); }
EXPORT void CharacterVirtual_SetListener(CharacterVirtual *self, CharacterContactListener *listener) { self->SetListener(listener); }
EXPORT void CharacterVirtual_SetPosition(CharacterVirtual *self, Float3 position) { self->SetPosition(In(position)); }

// CharacterVirtualSettings
EXPORT CharacterVirtualSettings *CharacterVirtualSettings_Create() { return Made(new CharacterVirtualSettings); }
EXPORT void CharacterVirtualSettings_SetCharacterPadding(CharacterVirtualSettings *self, float value) { self->mCharacterPadding = value; }
EXPORT void CharacterVirtualSettings_SetInnerBodyLayer(CharacterVirtualSettings *self, uint16 value) { self->mInnerBodyLayer = value; }
EXPORT void CharacterVirtualSettings_SetInnerBodyShape(CharacterVirtualSettings *self, Shape *value) { self->mInnerBodyShape = value; }

// CollideShapeSettings
EXPORT CollideShapeSettings *CollideShapeSettings_Create() { return Made(new CollideShapeSettings); }
EXPORT void CollideShapeSettings_Destroy(CollideShapeSettings *self) { delete self; }
EXPORT void CollideShapeSettings_SetBackFaceMode(CollideShapeSettings *self, EBackFaceMode value) { self->mBackFaceMode = value; }
EXPORT void CollideShapeSettings_SetMaxSeparationDistance(CollideShapeSettings *self, float value) { self->mMaxSeparationDistance = value; }

// CollisionGroup
EXPORT CollisionGroup *CollisionGroup_Create_2(const GroupFilter *filter, uint32 groupID, uint32 subGroupID) { return Made(new CollisionGroup(filter, groupID, subGroupID)); }
EXPORT void CollisionGroup_Destroy(CollisionGroup *self) { delete self; }

// CompoundShapeSettings
EXPORT void CompoundShapeSettings_AddShape_2(CompoundShapeSettings *self, Float3 position, Quad rotation, const Shape *shape, uint32 userData) { self->AddShape(In(position), In(rotation), shape, userData); }

// Constraint
EXPORT EConstraintSubType Constraint_GetSubType(Constraint *self) { return self->GetSubType(); }
EXPORT void Constraint_Release(Constraint *self) { self->Release(); }
EXPORT void Constraint_SetNumPositionStepsOverride(Constraint *self, uint32 n) { self->SetNumPositionStepsOverride(n); }
EXPORT void Constraint_SetNumVelocityStepsOverride(Constraint *self, uint32 n) { self->SetNumVelocityStepsOverride(n); }

// ConstraintSettings
EXPORT void ConstraintSettings_Release(ConstraintSettings *self) { self->Release(); }

// CylinderShape
EXPORT CylinderShape *CylinderShape_Create_3(float halfHeight, float radius, float convexRadius, const PhysicsMaterial *material) { return Made(new CylinderShape(halfHeight, radius, convexRadius, material)); }

// DefaultObjectLayerFilter
EXPORT DefaultObjectLayerFilter *DefaultObjectLayerFilter_Create(const ObjectLayerPairFilter *objectLayerPairFilter, uint16 layer) { return Made(new DefaultObjectLayerFilter(*objectLayerPairFilter, layer)); }
EXPORT void DefaultObjectLayerFilter_Destroy(DefaultObjectLayerFilter *self) { delete self; }

// DistanceConstraint
EXPORT float DistanceConstraint_GetTotalLambdaPosition(DistanceConstraint *self) { return self->GetTotalLambdaPosition(); }
EXPORT void DistanceConstraint_SetDistance(DistanceConstraint *self, float minDistance, float maxDistance) { self->SetDistance(minDistance, maxDistance); }
EXPORT void DistanceConstraint_SetLimitsSpringSettings(DistanceConstraint *self, const SpringSettings *limitsSpringSettings) { self->SetLimitsSpringSettings(*limitsSpringSettings); }

// DistanceConstraintSettings
EXPORT DistanceConstraintSettings *DistanceConstraintSettings_Create() { return Made(new DistanceConstraintSettings); }
EXPORT void DistanceConstraintSettings_SetMaxDistance(DistanceConstraintSettings *self, float value) { self->mMaxDistance = value; }
EXPORT void DistanceConstraintSettings_SetMinDistance(DistanceConstraintSettings *self, float value) { self->mMinDistance = value; }
EXPORT void DistanceConstraintSettings_SetPoint1(DistanceConstraintSettings *self, Float3 value) { self->mPoint1 = In(value); }
EXPORT void DistanceConstraintSettings_SetPoint2(DistanceConstraintSettings *self, Float3 value) { self->mPoint2 = In(value); }
EXPORT void DistanceConstraintSettings_SetSpace(DistanceConstraintSettings *self, EConstraintSpace value) { self->mSpace = value; }

// Factory
EXPORT Factory *Factory_Create() { return Made(new Factory); }
EXPORT void Factory_Destroy(Factory *self) { delete self; }

// FixedConstraint
EXPORT Float3 FixedConstraint_GetTotalLambdaPosition(FixedConstraint *self) { return Out(self->GetTotalLambdaPosition()); }
EXPORT Float3 FixedConstraint_GetTotalLambdaRotation(FixedConstraint *self) { return Out(self->GetTotalLambdaRotation()); }

// FixedConstraintSettings
EXPORT FixedConstraintSettings *FixedConstraintSettings_Create() { return Made(new FixedConstraintSettings); }
EXPORT void FixedConstraintSettings_SetAutoDetectPoint(FixedConstraintSettings *self, bool value) { self->mAutoDetectPoint = value; }
EXPORT void FixedConstraintSettings_SetSpace(FixedConstraintSettings *self, EConstraintSpace value) { self->mSpace = value; }

// GroupFilter
EXPORT void GroupFilter_Release(GroupFilter *self) { self->Release(); }

// GroupFilterTable
EXPORT GroupFilterTable *GroupFilterTable_Create(uint32 numSubGroups) { return Made(new GroupFilterTable(numSubGroups)); }
EXPORT void GroupFilterTable_DisableCollision(GroupFilterTable *self, uint32 subGroup1, uint32 subGroup2) { self->DisableCollision(subGroup1, subGroup2); }
EXPORT void GroupFilterTable_EnableCollision(GroupFilterTable *self, uint32 subGroup1, uint32 subGroup2) { self->EnableCollision(subGroup1, subGroup2); }
EXPORT bool GroupFilterTable_IsCollisionEnabled(GroupFilterTable *self, uint32 subGroup1, uint32 subGroup2) { return self->IsCollisionEnabled(subGroup1, subGroup2); }

// HeightFieldShapeSettings
EXPORT uint32 HeightFieldShapeSettings_CalculateBitsPerSampleForError(HeightFieldShapeSettings *self, float maxError) { return self->CalculateBitsPerSampleForError(maxError); }
EXPORT void HeightFieldShapeSettings_SetBitsPerSample(HeightFieldShapeSettings *self, uint32 value) { self->mBitsPerSample = value; }

// HingeConstraint
EXPORT float HingeConstraint_GetCurrentAngle(HingeConstraint *self) { return self->GetCurrentAngle(); }
EXPORT Float3 HingeConstraint_GetLocalSpaceHingeAxis1(HingeConstraint *self) { return Out(self->GetLocalSpaceHingeAxis1()); }
EXPORT Float3 HingeConstraint_GetLocalSpaceHingeAxis2(HingeConstraint *self) { return Out(self->GetLocalSpaceHingeAxis2()); }
EXPORT Float3 HingeConstraint_GetLocalSpacePoint1(HingeConstraint *self) { return Out(self->GetLocalSpacePoint1()); }
EXPORT Float3 HingeConstraint_GetLocalSpacePoint2(HingeConstraint *self) { return Out(self->GetLocalSpacePoint2()); }
EXPORT MotorSettings *HingeConstraint_GetMotorSettings(HingeConstraint *self) { return &self->GetMotorSettings(); }
EXPORT float HingeConstraint_GetTotalLambdaMotor(HingeConstraint *self) { return self->GetTotalLambdaMotor(); }
EXPORT Float3 HingeConstraint_GetTotalLambdaPosition(HingeConstraint *self) { return Out(self->GetTotalLambdaPosition()); }
EXPORT Pair HingeConstraint_GetTotalLambdaRotation(HingeConstraint *self) { return Out(self->GetTotalLambdaRotation()); }
EXPORT float HingeConstraint_GetTotalLambdaRotationLimits(HingeConstraint *self) { return self->GetTotalLambdaRotationLimits(); }
EXPORT void HingeConstraint_SetLimits(HingeConstraint *self, float limitsMin, float limitsMax) { self->SetLimits(limitsMin, limitsMax); }
EXPORT void HingeConstraint_SetLimitsSpringSettings(HingeConstraint *self, const SpringSettings *limitsSpringSettings) { self->SetLimitsSpringSettings(*limitsSpringSettings); }
EXPORT void HingeConstraint_SetMaxFrictionTorque(HingeConstraint *self, float frictionTorque) { self->SetMaxFrictionTorque(frictionTorque); }
EXPORT void HingeConstraint_SetMotorState(HingeConstraint *self, EMotorState state) { self->SetMotorState(state); }
EXPORT void HingeConstraint_SetTargetAngle(HingeConstraint *self, float angle) { self->SetTargetAngle(angle); }
EXPORT void HingeConstraint_SetTargetAngularVelocity(HingeConstraint *self, float angularVelocity) { self->SetTargetAngularVelocity(angularVelocity); }
EXPORT void HingeConstraint_SetTargetOrientationBS(HingeConstraint *self, Quad orientation) { self->SetTargetOrientationBS(In(orientation)); }

// HingeConstraintSettings
EXPORT HingeConstraintSettings *HingeConstraintSettings_Create() { return Made(new HingeConstraintSettings); }
EXPORT void HingeConstraintSettings_SetHingeAxis1(HingeConstraintSettings *self, Float3 value) { self->mHingeAxis1 = In(value); }
EXPORT void HingeConstraintSettings_SetHingeAxis2(HingeConstraintSettings *self, Float3 value) { self->mHingeAxis2 = In(value); }
EXPORT void HingeConstraintSettings_SetLimitsMax(HingeConstraintSettings *self, float value) { self->mLimitsMax = value; }
EXPORT void HingeConstraintSettings_SetLimitsMin(HingeConstraintSettings *self, float value) { self->mLimitsMin = value; }
EXPORT void HingeConstraintSettings_SetNormalAxis1(HingeConstraintSettings *self, Float3 value) { self->mNormalAxis1 = In(value); }
EXPORT void HingeConstraintSettings_SetNormalAxis2(HingeConstraintSettings *self, Float3 value) { self->mNormalAxis2 = In(value); }
EXPORT void HingeConstraintSettings_SetPoint1(HingeConstraintSettings *self, Float3 value) { self->mPoint1 = In(value); }
EXPORT void HingeConstraintSettings_SetPoint2(HingeConstraintSettings *self, Float3 value) { self->mPoint2 = In(value); }
EXPORT void HingeConstraintSettings_SetSpace(HingeConstraintSettings *self, EConstraintSpace value) { self->mSpace = value; }

// JobSystemSingleThreaded
EXPORT JobSystemSingleThreaded *JobSystemSingleThreaded_Create_2(uint32 maxJobs) { return Made(new JobSystemSingleThreaded(maxJobs)); }
EXPORT void JobSystemSingleThreaded_Destroy(JobSystemSingleThreaded *self) { delete self; }

// JobSystemThreadPool
EXPORT JobSystemThreadPool *JobSystemThreadPool_Create(uint32 maxJobs, uint32 maxBarriers, int numThreads) { return Made(new JobSystemThreadPool(maxJobs, maxBarriers, numThreads)); }
EXPORT void JobSystemThreadPool_Destroy(JobSystemThreadPool *self) { delete self; }

// LinearCurve
EXPORT void LinearCurve_AddPoint(LinearCurve *self, float x, float y) { self->AddPoint(x, y); }
EXPORT LinearCurve *LinearCurve_Create() { return Made(new LinearCurve); }
EXPORT void LinearCurve_Destroy(LinearCurve *self) { delete self; }
EXPORT void LinearCurve_Reserve(LinearCurve *self, uint32 numPoints) { self->Reserve(numPoints); }

// MassProperties
EXPORT MassProperties *MassProperties_Create() { return Made(new MassProperties); }
EXPORT void MassProperties_Destroy(MassProperties *self) { delete self; }
EXPORT void MassProperties_SetMass(MassProperties *self, float value) { self->mMass = value; }

// MotionProperties
EXPORT float MotionProperties_GetInverseMass(MotionProperties *self) { return self->GetInverseMass(); }
EXPORT Float3 MotionProperties_MultiplyWorldSpaceInverseInertiaByVector(MotionProperties *self, Quad bodyRotation, Float3 v) { return Out(self->MultiplyWorldSpaceInverseInertiaByVector(In(bodyRotation), In(v))); }
EXPORT void MotionProperties_SetInverseInertia(MotionProperties *self, Float3 diagonal, Quad rot) { self->SetInverseInertia(In(diagonal), In(rot)); }
EXPORT void MotionProperties_SetInverseMass(MotionProperties *self, float inverseMass) { self->SetInverseMass(inverseMass); }
EXPORT void MotionProperties_SetMaxAngularVelocity(MotionProperties *self, float angularVelocity) { self->SetMaxAngularVelocity(angularVelocity); }
EXPORT void MotionProperties_SetMaxLinearVelocity(MotionProperties *self, float linearVelocity) { self->SetMaxLinearVelocity(linearVelocity); }

// MotorcycleControllerSettings
EXPORT MotorcycleControllerSettings *MotorcycleControllerSettings_Create() { return Made(new MotorcycleControllerSettings); }
EXPORT void MotorcycleControllerSettings_SetLeanSpringConstant(MotorcycleControllerSettings *self, float value) { self->mLeanSpringConstant = value; }
EXPORT void MotorcycleControllerSettings_SetLeanSpringDamping(MotorcycleControllerSettings *self, float value) { self->mLeanSpringDamping = value; }
EXPORT void MotorcycleControllerSettings_SetMaxLeanAngle(MotorcycleControllerSettings *self, float value) { self->mMaxLeanAngle = value; }

// MotorSettings
EXPORT void MotorSettings_SetForceLimit(MotorSettings *self, float limit) { self->SetForceLimit(limit); }
EXPORT void MotorSettings_SetMinForceLimit(MotorSettings *self, float value) { self->mMinForceLimit = value; }
EXPORT void MotorSettings_SetMinTorqueLimit(MotorSettings *self, float value) { self->mMinTorqueLimit = value; }
EXPORT void MotorSettings_SetSpringSettings(MotorSettings *self, SpringSettings *value) { self->mSpringSettings = *value; }
EXPORT void MotorSettings_SetTorqueLimit(MotorSettings *self, float limit) { self->SetTorqueLimit(limit); }
EXPORT void MotorSettings_SetTorqueLimits(MotorSettings *self, float min, float max) { self->SetTorqueLimits(min, max); }

// ObjectLayerPairFilterTable
EXPORT ObjectLayerPairFilterTable *ObjectLayerPairFilterTable_Create(uint32 numObjectLayers) { return Made(new ObjectLayerPairFilterTable(numObjectLayers)); }
EXPORT void ObjectLayerPairFilterTable_Destroy(ObjectLayerPairFilterTable *self) { delete self; }
EXPORT void ObjectLayerPairFilterTable_EnableCollision(ObjectLayerPairFilterTable *self, uint16 layer1, uint16 layer2) { self->EnableCollision(layer1, layer2); }

// ObjectVsBroadPhaseLayerFilterTable
EXPORT ObjectVsBroadPhaseLayerFilterTable *ObjectVsBroadPhaseLayerFilterTable_Create(const BroadPhaseLayerInterface *broadPhaseLayerInterface, uint32 numBroadPhaseLayers, const ObjectLayerPairFilter *objectLayerPairFilter, uint32 numObjectLayers) { return Made(new ObjectVsBroadPhaseLayerFilterTable(*broadPhaseLayerInterface, numBroadPhaseLayers, *objectLayerPairFilter, numObjectLayers)); }
EXPORT void ObjectVsBroadPhaseLayerFilterTable_Destroy(ObjectVsBroadPhaseLayerFilterTable *self) { delete self; }

// OffsetCenterOfMassShape
EXPORT OffsetCenterOfMassShape *OffsetCenterOfMassShape_Create_3(const Shape *shape, Float3 offset) { return Made(new OffsetCenterOfMassShape(shape, In(offset))); }

// PhysicsSystem
EXPORT void PhysicsSystem_AddConstraint(PhysicsSystem *self, Constraint *constraint) { self->AddConstraint(constraint); }
EXPORT void PhysicsSystem_AddStepListener(PhysicsSystem *self, PhysicsStepListener *listener) { self->AddStepListener(listener); }
EXPORT PhysicsSystem *PhysicsSystem_Create() { return Made(new PhysicsSystem); }
EXPORT void PhysicsSystem_Destroy(PhysicsSystem *self) { delete self; }
EXPORT BodyInterface *PhysicsSystem_GetBodyInterface(PhysicsSystem *self) { return const_cast<BodyInterface *>(&self->GetBodyInterface()); }
EXPORT BodyLockInterfaceLocking *PhysicsSystem_GetBodyLockInterface(PhysicsSystem *self) { return const_cast<BodyLockInterfaceLocking *>(&self->GetBodyLockInterface()); }
EXPORT BodyLockInterfaceNoLock *PhysicsSystem_GetBodyLockInterfaceNoLock(PhysicsSystem *self) { return const_cast<BodyLockInterfaceNoLock *>(&self->GetBodyLockInterfaceNoLock()); }
EXPORT Float3 PhysicsSystem_GetGravity(PhysicsSystem *self) { return Out(self->GetGravity()); }
EXPORT NarrowPhaseQuery *PhysicsSystem_GetNarrowPhaseQuery(PhysicsSystem *self) { return const_cast<NarrowPhaseQuery *>(&self->GetNarrowPhaseQuery()); }
EXPORT void PhysicsSystem_GetPhysicsSettings(PhysicsSystem *self, PhysicsSettings *result) { *result = self->GetPhysicsSettings(); }
EXPORT void PhysicsSystem_Init(PhysicsSystem *self, uint32 maxBodies, uint32 numBodyMutexes, uint32 maxBodyPairs, uint32 maxContactConstraints, const BroadPhaseLayerInterface *broadPhaseLayerInterface, const ObjectVsBroadPhaseLayerFilter *objectVsBroadPhaseLayerFilter, const ObjectLayerPairFilter *objectLayerPairFilter) { self->Init(maxBodies, numBodyMutexes, maxBodyPairs, maxContactConstraints, *broadPhaseLayerInterface, *objectVsBroadPhaseLayerFilter, *objectLayerPairFilter); }
EXPORT void PhysicsSystem_OptimizeBroadPhase(PhysicsSystem *self) { self->OptimizeBroadPhase(); }
EXPORT void PhysicsSystem_RemoveConstraint(PhysicsSystem *self, Constraint *constraint) { self->RemoveConstraint(constraint); }
EXPORT void PhysicsSystem_RemoveStepListener(PhysicsSystem *self, PhysicsStepListener *listener) { self->RemoveStepListener(listener); }
EXPORT bool PhysicsSystem_RestoreState(PhysicsSystem *self, StateRecorder *stream, const StateRecorderFilter *filter) { return self->RestoreState(*stream, filter); }
EXPORT void PhysicsSystem_SaveState(PhysicsSystem *self, StateRecorder *stream, EStateRecorderState state, const StateRecorderFilter *filter) { self->SaveState(*stream, state, filter); }
EXPORT void PhysicsSystem_SetContactListener(PhysicsSystem *self, ContactListener *listener) { self->SetContactListener(listener); }
EXPORT void PhysicsSystem_SetGravity(PhysicsSystem *self, Float3 gravity) { self->SetGravity(In(gravity)); }
EXPORT void PhysicsSystem_SetPhysicsSettings(PhysicsSystem *self, const PhysicsSettings *settings) { self->SetPhysicsSettings(*settings); }
EXPORT EPhysicsUpdateError PhysicsSystem_Update(PhysicsSystem *self, float deltaTime, int collisionSteps, TempAllocator *tempAllocator, JobSystem *jobSystem) { return self->Update(deltaTime, collisionSteps, tempAllocator, jobSystem); }

// PointConstraint
EXPORT Float3 PointConstraint_GetTotalLambdaPosition(PointConstraint *self) { return Out(self->GetTotalLambdaPosition()); }

// PointConstraintSettings
EXPORT PointConstraintSettings *PointConstraintSettings_Create() { return Made(new PointConstraintSettings); }
EXPORT void PointConstraintSettings_SetPoint1(PointConstraintSettings *self, Float3 value) { self->mPoint1 = In(value); }
EXPORT void PointConstraintSettings_SetPoint2(PointConstraintSettings *self, Float3 value) { self->mPoint2 = In(value); }
EXPORT void PointConstraintSettings_SetSpace(PointConstraintSettings *self, EConstraintSpace value) { self->mSpace = value; }

// RayCastSettings
EXPORT RayCastSettings *RayCastSettings_Create() { return Made(new RayCastSettings); }
EXPORT void RayCastSettings_Destroy(RayCastSettings *self) { delete self; }
EXPORT void RayCastSettings_SetTreatConvexAsSolid(RayCastSettings *self, bool value) { self->mTreatConvexAsSolid = value; }

// RotatedTranslatedShape
EXPORT RotatedTranslatedShape *RotatedTranslatedShape_Create_3(Float3 position, Quad rotation, const Shape *shape) { return Made(new RotatedTranslatedShape(In(position), In(rotation), shape)); }

// ScaledShape
EXPORT ScaledShape *ScaledShape_Create_3(const Shape *shape, Float3 scale) { return Made(new ScaledShape(shape, In(scale))); }

// Shape
EXPORT Float3 Shape_GetCenterOfMass(Shape *self) { return Out(self->GetCenterOfMass()); }
EXPORT Box Shape_GetWorldSpaceBounds(Shape *self, const Float4x4 *centerOfMassTransform, Float3 scale) { return Out(self->GetWorldSpaceBounds(In(*centerOfMassTransform), In(scale))); }
EXPORT void Shape_Release(Shape *self) { self->Release(); }

// ShapeCastSettings
EXPORT ShapeCastSettings *ShapeCastSettings_Create() { return Made(new ShapeCastSettings); }
EXPORT void ShapeCastSettings_Destroy(ShapeCastSettings *self) { delete self; }

// ShapeFilter
EXPORT ShapeFilter *ShapeFilter_Create() { return Made(new ShapeFilter); }
EXPORT void ShapeFilter_Destroy(ShapeFilter *self) { delete self; }

// ShapeSettings
EXPORT void ShapeSettings_Release(ShapeSettings *self) { self->Release(); }

// SixDOFConstraint
EXPORT MotorSettings *SixDOFConstraint_GetMotorSettings(SixDOFConstraint *self, SixDOFConstraintSettings::EAxis axis, uint32 *inRange) { *inRange = axis < SixDOFConstraintSettings::EAxis::Num; return *inRange? &self->GetMotorSettings(axis) : nullptr; }
EXPORT Float3 SixDOFConstraint_GetTotalLambdaMotorRotation(SixDOFConstraint *self) { return Out(self->GetTotalLambdaMotorRotation()); }
EXPORT Float3 SixDOFConstraint_GetTotalLambdaPosition(SixDOFConstraint *self) { return Out(self->GetTotalLambdaPosition()); }
EXPORT Float3 SixDOFConstraint_GetTotalLambdaRotation(SixDOFConstraint *self) { return Out(self->GetTotalLambdaRotation()); }
EXPORT bool SixDOFConstraint_IsFixedAxis(SixDOFConstraint *self, SixDOFConstraintSettings::EAxis axis, uint32 *inRange) { *inRange = axis < SixDOFConstraintSettings::EAxis::Num; return *inRange && self->IsFixedAxis(axis); }
EXPORT void SixDOFConstraint_SetLimitsSpringSettings(SixDOFConstraint *self, SixDOFConstraintSettings::EAxis axis, const SpringSettings *limitsSpringSettings, uint32 *inRange) { *inRange = axis < SixDOFConstraintSettings::EAxis::Num; if (*inRange) self->SetLimitsSpringSettings(axis, *limitsSpringSettings); }
EXPORT void SixDOFConstraint_SetMaxFriction(SixDOFConstraint *self, SixDOFConstraintSettings::EAxis axis, float friction, uint32 *inRange) { *inRange = axis < SixDOFConstraintSettings::EAxis::Num; if (*inRange) self->SetMaxFriction(axis, friction); }
EXPORT void SixDOFConstraint_SetMotorState(SixDOFConstraint *self, SixDOFConstraintSettings::EAxis axis, EMotorState state, uint32 *inRange) { *inRange = axis < SixDOFConstraintSettings::EAxis::Num; if (*inRange) self->SetMotorState(axis, state); }
EXPORT void SixDOFConstraint_SetRotationLimits(SixDOFConstraint *self, Float3 limitMin, Float3 limitMax) { self->SetRotationLimits(In(limitMin), In(limitMax)); }
EXPORT void SixDOFConstraint_SetTargetAngularVelocityCS(SixDOFConstraint *self, Float3 angularVelocity) { self->SetTargetAngularVelocityCS(In(angularVelocity)); }
EXPORT void SixDOFConstraint_SetTargetOrientationBS(SixDOFConstraint *self, Quad orientation) { self->SetTargetOrientationBS(In(orientation)); }
EXPORT void SixDOFConstraint_SetTargetOrientationCS(SixDOFConstraint *self, Quad orientation) { self->SetTargetOrientationCS(In(orientation)); }
EXPORT void SixDOFConstraint_SetTargetPositionCS(SixDOFConstraint *self, Float3 position) { self->SetTargetPositionCS(In(position)); }
EXPORT void SixDOFConstraint_SetTargetVelocityCS(SixDOFConstraint *self, Float3 velocity) { self->SetTargetVelocityCS(In(velocity)); }
EXPORT void SixDOFConstraint_SetTranslationLimits(SixDOFConstraint *self, Float3 limitMin, Float3 limitMax) { self->SetTranslationLimits(In(limitMin), In(limitMax)); }

// SixDOFConstraintSettings
EXPORT SixDOFConstraintSettings *SixDOFConstraintSettings_Create() { return Made(new SixDOFConstraintSettings); }
EXPORT void SixDOFConstraintSettings_MakeFixedAxis(SixDOFConstraintSettings *self, SixDOFConstraintSettings::EAxis axis, uint32 *inRange) { *inRange = axis < SixDOFConstraintSettings::EAxis::Num; if (*inRange) self->MakeFixedAxis(axis); }
EXPORT void SixDOFConstraintSettings_MakeFreeAxis(SixDOFConstraintSettings *self, SixDOFConstraintSettings::EAxis axis, uint32 *inRange) { *inRange = axis < SixDOFConstraintSettings::EAxis::Num; if (*inRange) self->MakeFreeAxis(axis); }
EXPORT void SixDOFConstraintSettings_SetAxisX1(SixDOFConstraintSettings *self, Float3 value) { self->mAxisX1 = In(value); }
EXPORT void SixDOFConstraintSettings_SetAxisX2(SixDOFConstraintSettings *self, Float3 value) { self->mAxisX2 = In(value); }
EXPORT void SixDOFConstraintSettings_SetAxisY1(SixDOFConstraintSettings *self, Float3 value) { self->mAxisY1 = In(value); }
EXPORT void SixDOFConstraintSettings_SetAxisY2(SixDOFConstraintSettings *self, Float3 value) { self->mAxisY2 = In(value); }
EXPORT void SixDOFConstraintSettings_SetLimitedAxis(SixDOFConstraintSettings *self, SixDOFConstraintSettings::EAxis axis, float min, float max, uint32 *inRange) { *inRange = axis < SixDOFConstraintSettings::EAxis::Num; if (*inRange) self->SetLimitedAxis(axis, min, max); }
EXPORT void SixDOFConstraintSettings_SetPosition1(SixDOFConstraintSettings *self, Float3 value) { self->mPosition1 = In(value); }
EXPORT void SixDOFConstraintSettings_SetPosition2(SixDOFConstraintSettings *self, Float3 value) { self->mPosition2 = In(value); }
EXPORT void SixDOFConstraintSettings_SetSpace(SixDOFConstraintSettings *self, EConstraintSpace value) { self->mSpace = value; }
EXPORT void SixDOFConstraintSettings_SetSwingType(SixDOFConstraintSettings *self, ESwingType value) { self->mSwingType = value; }

// SliderConstraint
EXPORT float SliderConstraint_GetCurrentPosition(SliderConstraint *self) { return self->GetCurrentPosition(); }
EXPORT MotorSettings *SliderConstraint_GetMotorSettings(SliderConstraint *self) { return &self->GetMotorSettings(); }
EXPORT Pair SliderConstraint_GetTotalLambdaPosition(SliderConstraint *self) { return Out(self->GetTotalLambdaPosition()); }
EXPORT float SliderConstraint_GetTotalLambdaPositionLimits(SliderConstraint *self) { return self->GetTotalLambdaPositionLimits(); }
EXPORT Float3 SliderConstraint_GetTotalLambdaRotation(SliderConstraint *self) { return Out(self->GetTotalLambdaRotation()); }
EXPORT void SliderConstraint_SetLimits(SliderConstraint *self, float limitsMin, float limitsMax) { self->SetLimits(limitsMin, limitsMax); }
EXPORT void SliderConstraint_SetLimitsSpringSettings(SliderConstraint *self, const SpringSettings *limitsSpringSettings) { self->SetLimitsSpringSettings(*limitsSpringSettings); }
EXPORT void SliderConstraint_SetMaxFrictionForce(SliderConstraint *self, float frictionForce) { self->SetMaxFrictionForce(frictionForce); }
EXPORT void SliderConstraint_SetMotorState(SliderConstraint *self, EMotorState state) { self->SetMotorState(state); }
EXPORT void SliderConstraint_SetTargetPosition(SliderConstraint *self, float position) { self->SetTargetPosition(position); }
EXPORT void SliderConstraint_SetTargetVelocity(SliderConstraint *self, float velocity) { self->SetTargetVelocity(velocity); }

// SliderConstraintSettings
EXPORT SliderConstraintSettings *SliderConstraintSettings_Create() { return Made(new SliderConstraintSettings); }
EXPORT void SliderConstraintSettings_SetLimitsMax(SliderConstraintSettings *self, float value) { self->mLimitsMax = value; }
EXPORT void SliderConstraintSettings_SetLimitsMin(SliderConstraintSettings *self, float value) { self->mLimitsMin = value; }
EXPORT void SliderConstraintSettings_SetNormalAxis1(SliderConstraintSettings *self, Float3 value) { self->mNormalAxis1 = In(value); }
EXPORT void SliderConstraintSettings_SetNormalAxis2(SliderConstraintSettings *self, Float3 value) { self->mNormalAxis2 = In(value); }
EXPORT void SliderConstraintSettings_SetPoint1(SliderConstraintSettings *self, Float3 value) { self->mPoint1 = In(value); }
EXPORT void SliderConstraintSettings_SetPoint2(SliderConstraintSettings *self, Float3 value) { self->mPoint2 = In(value); }
EXPORT void SliderConstraintSettings_SetSliderAxis1(SliderConstraintSettings *self, Float3 value) { self->mSliderAxis1 = In(value); }
EXPORT void SliderConstraintSettings_SetSliderAxis2(SliderConstraintSettings *self, Float3 value) { self->mSliderAxis2 = In(value); }
EXPORT void SliderConstraintSettings_SetSpace(SliderConstraintSettings *self, EConstraintSpace value) { self->mSpace = value; }

// SoftBodyCreationSettings
EXPORT SoftBodyCreationSettings *SoftBodyCreationSettings_Create_2(const SoftBodySharedSettings *settings, Float3 position, Quad rotation, uint16 objectLayer) { return Made(new SoftBodyCreationSettings(settings, In(position), In(rotation), objectLayer)); }
EXPORT void SoftBodyCreationSettings_Destroy(SoftBodyCreationSettings *self) { delete self; }
EXPORT void SoftBodyCreationSettings_SetFacesDoubleSided(SoftBodyCreationSettings *self, bool value) { self->mFacesDoubleSided = value; }
EXPORT void SoftBodyCreationSettings_SetFriction(SoftBodyCreationSettings *self, float value) { self->mFriction = value; }
EXPORT void SoftBodyCreationSettings_SetGravityFactor(SoftBodyCreationSettings *self, float value) { self->mGravityFactor = value; }
EXPORT void SoftBodyCreationSettings_SetLinearDamping(SoftBodyCreationSettings *self, float value) { self->mLinearDamping = value; }
EXPORT void SoftBodyCreationSettings_SetMakeRotationIdentity(SoftBodyCreationSettings *self, bool value) { self->mMakeRotationIdentity = value; }
EXPORT void SoftBodyCreationSettings_SetNumIterations(SoftBodyCreationSettings *self, uint32 value) { self->mNumIterations = value; }
EXPORT void SoftBodyCreationSettings_SetPressure(SoftBodyCreationSettings *self, float value) { self->mPressure = value; }
EXPORT void SoftBodyCreationSettings_SetUpdatePosition(SoftBodyCreationSettings *self, bool value) { self->mUpdatePosition = value; }
EXPORT void SoftBodyCreationSettings_SetVertexRadius(SoftBodyCreationSettings *self, float value) { self->mVertexRadius = value; }

// SoftBodySharedSettings
EXPORT void SoftBodySharedSettings_AddFace(SoftBodySharedSettings *self, const SoftBodySharedSettings::Face *face) { self->AddFace(*face); }
EXPORT SoftBodySharedSettings *SoftBodySharedSettings_Create() { return Made(new SoftBodySharedSettings); }
EXPORT void SoftBodySharedSettings_Optimize(SoftBodySharedSettings *self) { self->Optimize(); }
EXPORT void SoftBodySharedSettings_Release(SoftBodySharedSettings *self) { self->Release(); }

// SphereShape
EXPORT SphereShape *SphereShape_Create_3(float radius, const PhysicsMaterial *material) { return Made(new SphereShape(radius, material)); }

// SpringSettings
EXPORT SpringSettings *SpringSettings_Create_2(ESpringMode mode, float frequencyOrStiffness, float damping) { return Made(new SpringSettings(mode, frequencyOrStiffness, damping)); }
EXPORT void SpringSettings_Destroy(SpringSettings *self) { delete self; }
EXPORT void SpringSettings_SetDamping(SpringSettings *self, float value) { self->mDamping = value; }
EXPORT void SpringSettings_SetFrequency(SpringSettings *self, float value) { self->mFrequency = value; }
EXPORT void SpringSettings_SetStiffness(SpringSettings *self, float value) { self->mStiffness = value; }

// StateRecorderImpl
EXPORT void StateRecorderImpl_Clear(StateRecorderImpl *self) { self->Clear(); }
EXPORT StateRecorderImpl *StateRecorderImpl_Create() { return Made(new StateRecorderImpl); }
EXPORT void StateRecorderImpl_Destroy(StateRecorderImpl *self) { delete self; }
EXPORT size_t StateRecorderImpl_GetDataSize(StateRecorderImpl *self) { return self->GetDataSize(); }
EXPORT void StateRecorderImpl_Rewind(StateRecorderImpl *self) { self->Rewind(); }

// StaticCompoundShapeSettings
EXPORT StaticCompoundShapeSettings *StaticCompoundShapeSettings_Create() { return Made(new StaticCompoundShapeSettings); }

// StreamIn
EXPORT bool StreamIn_IsFailed(StreamIn *self) { return self->IsFailed(); }

// SwingTwistConstraint
EXPORT MotorSettings *SwingTwistConstraint_GetSwingMotorSettings(SwingTwistConstraint *self) { return const_cast<MotorSettings *>(&self->GetSwingMotorSettings()); }
EXPORT Float3 SwingTwistConstraint_GetTotalLambdaMotor(SwingTwistConstraint *self) { return Out(self->GetTotalLambdaMotor()); }
EXPORT Float3 SwingTwistConstraint_GetTotalLambdaPosition(SwingTwistConstraint *self) { return Out(self->GetTotalLambdaPosition()); }
EXPORT float SwingTwistConstraint_GetTotalLambdaSwingY(SwingTwistConstraint *self) { return self->GetTotalLambdaSwingY(); }
EXPORT float SwingTwistConstraint_GetTotalLambdaSwingZ(SwingTwistConstraint *self) { return self->GetTotalLambdaSwingZ(); }
EXPORT float SwingTwistConstraint_GetTotalLambdaTwist(SwingTwistConstraint *self) { return self->GetTotalLambdaTwist(); }
EXPORT MotorSettings *SwingTwistConstraint_GetTwistMotorSettings(SwingTwistConstraint *self) { return const_cast<MotorSettings *>(&self->GetTwistMotorSettings()); }
EXPORT void SwingTwistConstraint_SetMaxFrictionTorque(SwingTwistConstraint *self, float frictionTorque) { self->SetMaxFrictionTorque(frictionTorque); }
EXPORT void SwingTwistConstraint_SetNormalHalfConeAngle(SwingTwistConstraint *self, float angle) { self->SetNormalHalfConeAngle(angle); }
EXPORT void SwingTwistConstraint_SetPlaneHalfConeAngle(SwingTwistConstraint *self, float angle) { self->SetPlaneHalfConeAngle(angle); }
EXPORT void SwingTwistConstraint_SetSwingMotorState(SwingTwistConstraint *self, EMotorState state) { self->SetSwingMotorState(state); }
EXPORT void SwingTwistConstraint_SetTargetOrientationBS(SwingTwistConstraint *self, Quad orientation) { self->SetTargetOrientationBS(In(orientation)); }
EXPORT void SwingTwistConstraint_SetTwistMaxAngle(SwingTwistConstraint *self, float angle) { self->SetTwistMaxAngle(angle); }
EXPORT void SwingTwistConstraint_SetTwistMinAngle(SwingTwistConstraint *self, float angle) { self->SetTwistMinAngle(angle); }
EXPORT void SwingTwistConstraint_SetTwistMotorState(SwingTwistConstraint *self, EMotorState state) { self->SetTwistMotorState(state); }

// SwingTwistConstraintSettings
EXPORT SwingTwistConstraintSettings *SwingTwistConstraintSettings_Create() { return Made(new SwingTwistConstraintSettings); }
EXPORT void SwingTwistConstraintSettings_SetNormalHalfConeAngle(SwingTwistConstraintSettings *self, float value) { self->mNormalHalfConeAngle = value; }
EXPORT void SwingTwistConstraintSettings_SetPlaneAxis1(SwingTwistConstraintSettings *self, Float3 value) { self->mPlaneAxis1 = In(value); }
EXPORT void SwingTwistConstraintSettings_SetPlaneAxis2(SwingTwistConstraintSettings *self, Float3 value) { self->mPlaneAxis2 = In(value); }
EXPORT void SwingTwistConstraintSettings_SetPlaneHalfConeAngle(SwingTwistConstraintSettings *self, float value) { self->mPlaneHalfConeAngle = value; }
EXPORT void SwingTwistConstraintSettings_SetPosition1(SwingTwistConstraintSettings *self, Float3 value) { self->mPosition1 = In(value); }
EXPORT void SwingTwistConstraintSettings_SetPosition2(SwingTwistConstraintSettings *self, Float3 value) { self->mPosition2 = In(value); }
EXPORT void SwingTwistConstraintSettings_SetSpace(SwingTwistConstraintSettings *self, EConstraintSpace value) { self->mSpace = value; }
EXPORT void SwingTwistConstraintSettings_SetTwistAxis1(SwingTwistConstraintSettings *self, Float3 value) { self->mTwistAxis1 = In(value); }
EXPORT void SwingTwistConstraintSettings_SetTwistAxis2(SwingTwistConstraintSettings *self, Float3 value) { self->mTwistAxis2 = In(value); }
EXPORT void SwingTwistConstraintSettings_SetTwistMaxAngle(SwingTwistConstraintSettings *self, float value) { self->mTwistMaxAngle = value; }
EXPORT void SwingTwistConstraintSettings_SetTwistMinAngle(SwingTwistConstraintSettings *self, float value) { self->mTwistMinAngle = value; }

// TempAllocatorImpl
EXPORT TempAllocatorImpl *TempAllocatorImpl_Create(size_t size) { return Made(new TempAllocatorImpl(size)); }
EXPORT void TempAllocatorImpl_Destroy(TempAllocatorImpl *self) { delete self; }

// TrackedVehicleController
EXPORT VehicleEngine *TrackedVehicleController_GetEngine(TrackedVehicleController *self) { return const_cast<VehicleEngine *>(&self->GetEngine()); }
EXPORT VehicleTransmission *TrackedVehicleController_GetTransmission(TrackedVehicleController *self) { return const_cast<VehicleTransmission *>(&self->GetTransmission()); }
EXPORT void TrackedVehicleController_SetDriverInput(TrackedVehicleController *self, float forward, float leftRatio, float rightRatio, float brake) { self->SetDriverInput(forward, leftRatio, rightRatio, brake); }

// TrackedVehicleControllerSettings
EXPORT TrackedVehicleControllerSettings *TrackedVehicleControllerSettings_Create() { return Made(new TrackedVehicleControllerSettings); }
EXPORT void TrackedVehicleControllerSettings_SetEngine(TrackedVehicleControllerSettings *self, VehicleEngineSettings *value) { self->mEngine = *value; }
EXPORT void TrackedVehicleControllerSettings_SetTransmission(TrackedVehicleControllerSettings *self, VehicleTransmissionSettings *value) { self->mTransmission = *value; }

// VehicleCollisionTester
EXPORT void VehicleCollisionTester_Release(VehicleCollisionTester *self) { self->Release(); }
EXPORT void VehicleCollisionTester_SetObjectLayerFilter(VehicleCollisionTester *self, const ObjectLayerFilter *filter) { self->SetObjectLayerFilter(filter); }

// VehicleCollisionTesterCastCylinder
EXPORT VehicleCollisionTesterCastCylinder *VehicleCollisionTesterCastCylinder_Create(uint16 objectLayer, float convexRadiusFraction) { return Made(new VehicleCollisionTesterCastCylinder(objectLayer, convexRadiusFraction)); }

// VehicleCollisionTesterCastSphere
EXPORT VehicleCollisionTesterCastSphere *VehicleCollisionTesterCastSphere_Create(uint16 objectLayer, float radius, Float3 up, float maxSlopeAngle) { return Made(new VehicleCollisionTesterCastSphere(objectLayer, radius, In(up), maxSlopeAngle)); }

// VehicleCollisionTesterRay
EXPORT VehicleCollisionTesterRay *VehicleCollisionTesterRay_Create(uint16 objectLayer, Float3 up, float maxSlopeAngle) { return Made(new VehicleCollisionTesterRay(objectLayer, In(up), maxSlopeAngle)); }

// VehicleConstraint
EXPORT VehicleConstraint *VehicleConstraint_Create(Body *vehicleBody, const VehicleConstraintSettings *settings) { return Made(new VehicleConstraint(*vehicleBody, *settings)); }
EXPORT VehicleController *VehicleConstraint_GetController(VehicleConstraint *self) { return const_cast<VehicleController *>(self->GetController()); }
EXPORT void VehicleConstraint_SetVehicleCollisionTester(VehicleConstraint *self, const VehicleCollisionTester *tester) { self->SetVehicleCollisionTester(tester); }

// VehicleConstraintSettings
EXPORT VehicleConstraintSettings *VehicleConstraintSettings_Create() { return Made(new VehicleConstraintSettings); }
EXPORT void VehicleConstraintSettings_SetController(VehicleConstraintSettings *self, VehicleControllerSettings *value) { self->mController = value; }
EXPORT void VehicleConstraintSettings_SetForward(VehicleConstraintSettings *self, Float3 value) { self->mForward = In(value); }
EXPORT void VehicleConstraintSettings_SetMaxPitchRollAngle(VehicleConstraintSettings *self, float value) { self->mMaxPitchRollAngle = value; }
EXPORT void VehicleConstraintSettings_SetUp(VehicleConstraintSettings *self, Float3 value) { self->mUp = In(value); }

// VehicleControllerSettings
EXPORT void VehicleControllerSettings_Release(VehicleControllerSettings *self) { self->Release(); }

// VehicleEngine
EXPORT float VehicleEngine_GetCurrentRPM(VehicleEngine *self) { return self->GetCurrentRPM(); }

// VehicleEngineSettings
EXPORT VehicleEngineSettings *VehicleEngineSettings_Create() { return Made(new VehicleEngineSettings); }
EXPORT void VehicleEngineSettings_Destroy(VehicleEngineSettings *self) { delete self; }
EXPORT void VehicleEngineSettings_SetAngularDamping(VehicleEngineSettings *self, float value) { self->mAngularDamping = value; }
EXPORT void VehicleEngineSettings_SetInertia(VehicleEngineSettings *self, float value) { self->mInertia = value; }
EXPORT void VehicleEngineSettings_SetMaxRPM(VehicleEngineSettings *self, float value) { self->mMaxRPM = value; }
EXPORT void VehicleEngineSettings_SetMaxTorque(VehicleEngineSettings *self, float value) { self->mMaxTorque = value; }
EXPORT void VehicleEngineSettings_SetMinRPM(VehicleEngineSettings *self, float value) { self->mMinRPM = value; }
EXPORT void VehicleEngineSettings_SetNormalizedTorque(VehicleEngineSettings *self, LinearCurve *value) { self->mNormalizedTorque = *value; }

// VehicleTrackSettings
EXPORT void VehicleTrackSettings_SetDifferentialRatio(VehicleTrackSettings *self, float value) { self->mDifferentialRatio = value; }
EXPORT void VehicleTrackSettings_SetDrivenWheel(VehicleTrackSettings *self, uint32 value) { self->mDrivenWheel = value; }
EXPORT void VehicleTrackSettings_SetMaxBrakeTorque(VehicleTrackSettings *self, float value) { self->mMaxBrakeTorque = value; }

// VehicleTransmission
EXPORT int VehicleTransmission_GetCurrentGear(VehicleTransmission *self) { return self->GetCurrentGear(); }
EXPORT bool VehicleTransmission_IsSwitchingGear(VehicleTransmission *self) { return self->IsSwitchingGear(); }
EXPORT void VehicleTransmission_Set(VehicleTransmission *self, int currentGear, float clutchFriction) { self->Set(currentGear, clutchFriction); }

// VehicleTransmissionSettings
EXPORT VehicleTransmissionSettings *VehicleTransmissionSettings_Create() { return Made(new VehicleTransmissionSettings); }
EXPORT void VehicleTransmissionSettings_Destroy(VehicleTransmissionSettings *self) { delete self; }
EXPORT void VehicleTransmissionSettings_SetClutchStrength(VehicleTransmissionSettings *self, float value) { self->mClutchStrength = value; }
EXPORT void VehicleTransmissionSettings_SetMode(VehicleTransmissionSettings *self, ETransmissionMode value) { self->mMode = value; }
EXPORT void VehicleTransmissionSettings_SetShiftDownRPM(VehicleTransmissionSettings *self, float value) { self->mShiftDownRPM = value; }
EXPORT void VehicleTransmissionSettings_SetShiftUpRPM(VehicleTransmissionSettings *self, float value) { self->mShiftUpRPM = value; }
EXPORT void VehicleTransmissionSettings_SetSwitchLatency(VehicleTransmissionSettings *self, float value) { self->mSwitchLatency = value; }
EXPORT void VehicleTransmissionSettings_SetSwitchTime(VehicleTransmissionSettings *self, float value) { self->mSwitchTime = value; }

// Wheel
EXPORT float Wheel_GetAngularVelocity(Wheel *self) { return self->GetAngularVelocity(); }
EXPORT Float3 Wheel_GetContactNormal(Wheel *self) { return Out(self->GetContactNormal()); }
EXPORT Float3 Wheel_GetContactPosition(Wheel *self) { return Out(self->GetContactPosition()); }
EXPORT float Wheel_GetRotationAngle(Wheel *self) { return self->GetRotationAngle(); }
EXPORT float Wheel_GetSteerAngle(Wheel *self) { return self->GetSteerAngle(); }
EXPORT float Wheel_GetSuspensionLength(Wheel *self) { return self->GetSuspensionLength(); }
EXPORT bool Wheel_HasContact(Wheel *self) { return self->HasContact(); }

// WheeledVehicleController
EXPORT VehicleEngine *WheeledVehicleController_GetEngine(WheeledVehicleController *self) { return const_cast<VehicleEngine *>(&self->GetEngine()); }
EXPORT VehicleTransmission *WheeledVehicleController_GetTransmission(WheeledVehicleController *self) { return const_cast<VehicleTransmission *>(&self->GetTransmission()); }
EXPORT void WheeledVehicleController_SetDriverInput(WheeledVehicleController *self, float forward, float right, float brake, float handBrake) { self->SetDriverInput(forward, right, brake, handBrake); }

// WheeledVehicleControllerSettings
EXPORT WheeledVehicleControllerSettings *WheeledVehicleControllerSettings_Create() { return Made(new WheeledVehicleControllerSettings); }
EXPORT void WheeledVehicleControllerSettings_SetDifferentialLimitedSlipRatio(WheeledVehicleControllerSettings *self, float value) { self->mDifferentialLimitedSlipRatio = value; }
EXPORT void WheeledVehicleControllerSettings_SetEngine(WheeledVehicleControllerSettings *self, VehicleEngineSettings *value) { self->mEngine = *value; }
EXPORT void WheeledVehicleControllerSettings_SetTransmission(WheeledVehicleControllerSettings *self, VehicleTransmissionSettings *value) { self->mTransmission = *value; }

// WheelSettings
EXPORT void WheelSettings_Release(WheelSettings *self) { self->Release(); }
EXPORT void WheelSettings_SetPosition(WheelSettings *self, Float3 value) { self->mPosition = In(value); }
EXPORT void WheelSettings_SetRadius(WheelSettings *self, float value) { self->mRadius = value; }
EXPORT void WheelSettings_SetSuspensionMaxLength(WheelSettings *self, float value) { self->mSuspensionMaxLength = value; }
EXPORT void WheelSettings_SetSuspensionMinLength(WheelSettings *self, float value) { self->mSuspensionMinLength = value; }
EXPORT void WheelSettings_SetSuspensionSpring(WheelSettings *self, SpringSettings *value) { self->mSuspensionSpring = *value; }
EXPORT void WheelSettings_SetWheelForward(WheelSettings *self, Float3 value) { self->mWheelForward = In(value); }
EXPORT void WheelSettings_SetWidth(WheelSettings *self, float value) { self->mWidth = value; }

// WheelSettingsTV
EXPORT WheelSettingsTV *WheelSettingsTV_Create() { return Made(new WheelSettingsTV); }
EXPORT void WheelSettingsTV_SetLateralFriction(WheelSettingsTV *self, float value) { self->mLateralFriction = value; }
EXPORT void WheelSettingsTV_SetLongitudinalFriction(WheelSettingsTV *self, float value) { self->mLongitudinalFriction = value; }

// WheelSettingsWV
EXPORT WheelSettingsWV *WheelSettingsWV_Create() { return Made(new WheelSettingsWV); }
EXPORT void WheelSettingsWV_SetInertia(WheelSettingsWV *self, float value) { self->mInertia = value; }
EXPORT void WheelSettingsWV_SetLateralFriction(WheelSettingsWV *self, LinearCurve *value) { self->mLateralFriction = *value; }
EXPORT void WheelSettingsWV_SetLongitudinalFriction(WheelSettingsWV *self, LinearCurve *value) { self->mLongitudinalFriction = *value; }
EXPORT void WheelSettingsWV_SetMaxBrakeTorque(WheelSettingsWV *self, float value) { self->mMaxBrakeTorque = value; }
EXPORT void WheelSettingsWV_SetMaxHandBrakeTorque(WheelSettingsWV *self, float value) { self->mMaxHandBrakeTorque = value; }
EXPORT void WheelSettingsWV_SetMaxSteerAngle(WheelSettingsWV *self, float value) { self->mMaxSteerAngle = value; }

// WheelWV
EXPORT float WheelWV_GetLateralSlip(WheelWV *self) { return self->mLateralSlip; }
EXPORT float WheelWV_GetLongitudinalSlip(WheelWV *self) { return self->mLongitudinalSlip; }
