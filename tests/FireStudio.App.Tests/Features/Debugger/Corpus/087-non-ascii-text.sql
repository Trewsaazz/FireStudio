-- run: select * from accents('é')
create procedure accents (p varchar(20) character set utf8) returns (r varchar(40) character set utf8)
as
begin
  -- ñandú, ünïcode, 日本語: columns after these characters are counted in bytes by Firebird
  r = 'çá' || p || '日本';
  suspend;
end
