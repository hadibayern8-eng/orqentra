import { Module } from '@nestjs/common';
import { TypeOrmModule } from '@nestjs/typeorm';
import { OrganizationMembershipEntity } from './entities/organization-membership.entity.js';
import { MembershipsService } from './memberships.service.js';

@Module({
  imports: [TypeOrmModule.forFeature([OrganizationMembershipEntity])],
  providers: [MembershipsService],
  exports: [MembershipsService],
})
export class MembershipsModule {}
