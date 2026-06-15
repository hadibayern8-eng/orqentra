import {
  Body,
  Controller,
  HttpCode,
  HttpStatus,
  Post,
  Req,
  UseGuards,
} from '@nestjs/common';
import type { Request } from 'express';
import { AuthService, AuthTokensResponse } from './auth.service.js';
import { LoginDto } from './dto/login.dto.js';
import { RegisterOrgAdminDto } from './dto/register-org-admin.dto.js';
import { RefreshDto, LogoutDto } from './dto/refresh-logout.dto.js';
import { JwtAuthGuard } from './guards/jwt-auth.guard.js';
import { CurrentUser } from '../common/decorators/current-user.decorator.js';
import type { JwtPayload } from './jwt/jwt-payload.interface.js';

@Controller('auth')
export class AuthController {
  constructor(private readonly authService: AuthService) {}

  @Post('register')
  @HttpCode(HttpStatus.CREATED)
  register(
    @Body() body: RegisterOrgAdminDto,
  ): Promise<{ userId: string; email: string }> {
    return this.authService.registerOrgAdmin(body);
  }

  @Post('login')
  @HttpCode(HttpStatus.OK)
  login(
    @Body() body: LoginDto,
    @Req() req: Request,
  ): Promise<AuthTokensResponse> {
    return this.authService.login(body, {
      ipAddress: req.ip ?? null,
      userAgent: (req.headers['user-agent'] as string | undefined) ?? null,
    });
  }

  @Post('refresh')
  @HttpCode(HttpStatus.OK)
  refresh(
    @Body() body: RefreshDto,
    @Req() req: Request,
  ): Promise<AuthTokensResponse> {
    return this.authService.refresh(body.refreshToken, {
      ipAddress: req.ip ?? null,
      userAgent: (req.headers['user-agent'] as string | undefined) ?? null,
    });
  }

  @UseGuards(JwtAuthGuard)
  @Post('logout')
  @HttpCode(HttpStatus.NO_CONTENT)
  async logout(
    @Body() body: LogoutDto,
    @CurrentUser() user: JwtPayload,
  ): Promise<void> {
    await this.authService.logout(body.refreshToken, user.org);
  }
}
